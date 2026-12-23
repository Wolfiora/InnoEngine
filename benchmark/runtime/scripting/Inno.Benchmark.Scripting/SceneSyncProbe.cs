using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using Inno.Core.Jobs;
using Inno.Editor.Project;
using Inno.Editor.ScriptExecution;
using Inno.Input;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;
using Inno.Scripting.Reload.Integration.Tests;

namespace Inno.Benchmark.Scripting;

internal sealed class SceneSyncProbe(
    int count,
    int samples
) {
    internal void Run(string directory)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(samples);

        using IDisposable entry = JobResourceManager.instance.EnterEntry();
        using EngineHost host = ScriptExecutionTestHost.CreateHost();
        using EditorProject project = EditorProject.Open(directory, host, ScriptExecutionTestHost.CreateLaunch().FileName);
        using RuntimeSession source = host.CreateSession(new RuntimeSessionOptions { kind = RuntimeSessionKind.Play });
        using IDisposable scope = source.EnterExecutionScope();
        var scene = new GameScene("Siblings");
        source.scenes.LoadSceneAdditive(scene);
        Transform parent = scene.CreateObject("Parent").transform;
        for (int index = 1; index < count; index++)
        {
            scene.CreateObject(index.ToString(CultureInfo.InvariantCulture)).transform.SetParent(parent);
        }

        var fixture = new ScriptFixture(project, packages: false);
        fixture.Prepare();
        ScriptCompilationResult initial = Compile();
        ScriptExecutionSceneSet baseline = Capture();
        var supervisor = new ScriptExecutionSupervisor(
            ScriptExecutionTestHost.buildID,
            () => ScriptExecutionTestHost.CreateLaunch("--load-closure", directory)
        );
        try
        {
            using var world = new ScriptExecutionSession(project, supervisor);
            world.Prepare(initial, baseline);
            Publish();
            ScriptExecutionIdentity identity = world.active!.Value;
            for (int index = -2; index < samples; index++)
            {
                long start = Stopwatch.GetTimestamp();
                long sum = 0;
                foreach (Transform child in parent.children)
                {
                    sum += child.siblingIndex;
                }
                double lookup = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (sum != (long)(count - 1) * (count - 2) / 2)
                {
                    throw new InvalidDataException("Unexpected sibling order.");
                }

                long allocated = GC.GetAllocatedBytesForCurrentThread();
                start = Stopwatch.GetTimestamp();
                ScriptExecutionSceneSet captured = Capture();
                double local = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                if (!captured.scenes[0].Span.SequenceEqual(baseline.scenes[0].Span))
                {
                    throw new InvalidDataException("The source changed between captures.");
                }

                start = Stopwatch.GetTimestamp();
                ScriptExecutionCheckpoint? checkpoint = supervisor.CaptureCheckpointAsync(identity).AsTask().GetAwaiter().GetResult();
                double roundTrip = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (checkpoint is null) throw new InvalidDataException("The worker declined the checkpoint.");

                start = Stopwatch.GetTimestamp();
                ScriptExecutionHierarchy? hierarchy = world.ReadHierarchyAsync(identity).AsTask().GetAwaiter().GetResult();
                double projection = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (index < 0) continue;

                string report = JsonSerializer.Serialize(new
                {
                    count,
                    index,
                    lookup,
                    local,
                    allocated,
                    roundTrip,
                    projection,
                    objects = hierarchy?.scenes[0].objects.Length
                });
                Console.WriteLine(report);
            }

            GameObject target = parent.children[^1].gameObject;
            for (int index = -2; index < samples; index++)
            {
                target.name = $"Changed {index:D3}";
                long start = Stopwatch.GetTimestamp();
                ScriptExecutionSceneSet changed = Capture();
                double sparse = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (changed.scenes[0].Span.SequenceEqual(baseline.scenes[0].Span))
                {
                    throw new InvalidDataException("The updated object was not captured.");
                }
                if (index >= 0)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { count, index, sparse }));
                }
            }

            world.Pause();
            world.Step(10, new EditorExecutionInput().Encode(InputSnapshot.empty), default);
            fixture.Save(1);
            project.assets.Rescan();
            world.Prepare(Compile());
            Publish();
            string handoff = JsonSerializer.Serialize(new
            {
                generation = world.active!.Value.generation,
                restored = world.hierarchy?.scenes[0].objects.Length,
                frame = world.ReadState().frameCount
            });
            Console.WriteLine(handoff);

            void Publish()
            {
                if (!SpinWait.SpinUntil(world.TryPublish, TimeSpan.FromSeconds(40)))
                {
                    throw new TimeoutException("The scene was not published.");
                }
            }
        }
        finally
        {
            supervisor.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        ScriptCompilationResult Compile()
        {
            ScriptCompilationResult result = project.compiler.CompileAuthoringGenerationAsync().GetAwaiter().GetResult();
            if (!result.success)
            {
                throw new InvalidOperationException(string.Join(Environment.NewLine, result.diagnostics));
            }
            return result;
        }

        ScriptExecutionSceneSet Capture()
        {
            (Guid? active, IReadOnlyList<ReadOnlyMemory<byte>> scenes) = source.CaptureSceneSet(
                ScriptExecutionSceneSet.SCENE_LIMIT,
                ScriptExecutionSceneSet.SCENE_BYTES_LIMIT
            );
            return new ScriptExecutionSceneSet(active, scenes);
        }
    }
}

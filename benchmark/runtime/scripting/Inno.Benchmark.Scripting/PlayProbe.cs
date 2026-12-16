using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using Inno.Adapter.Input;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Jobs;
using Inno.Editor.Application;
using Inno.Editor.Audio;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Editor.ScriptExecution;
using Inno.Editor.Scripting;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Benchmark.Scripting;

/// <summary>
/// Pumps the Editor's headless owner thread at 60 Hz and observes each new Play generation through its first Update.
/// </summary>
internal sealed class PlayProbe(
    EditorProductSession product,
    ScriptFixture fixture
) {
    private const float DELTA = 1f / 60f;

    private ScriptExecutionSession? m_world;
    private float m_elapsed;
    private long m_frameStart;

    internal void Run(int samples)
    {
        using var input = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        using IDisposable endpoint = routing.Register(
            EditorViewportInputs.GAME_VIEW,
            input.ProcessEvent,
            () => input.textInputRequest,
            () => input.connectedGamepads
        );
        using var audio = new EditorAudioHost(
            product.engine.types,
            product.project.assets,
            product.engine.diagnostics,
            static () => new MutedAudioDevice(),
            static () => new AudioProjectSettings(),
            allowMutedDeviceFallback: false
        );
        var loop = new EditorPlayModeLoop
        {
            execution = new EditorPlayExecutionOptions
            {
                createSession = () => m_world = new ScriptExecutionSession(product.project, product.execution!),
                input = new InputExecutionContext(),
                inputBackend = new InputBackend(input.CreateBackend),
                encodeInput = new EditorExecutionInput().Encode,
                releaseOutput = static () => {}
            }
        };
        var previews = new EditorPreviewOptions
        {
            execution = loop.execution,
            inputs = routing
        };
        var options = new RuntimeSessionOptions { kind = RuntimeSessionKind.Play, applicationID = "inno.editor.play" };
        using EditorInteractionRuntime runtime = product.CreateInteractionRuntime(
            [loop, input, routing, audio, options, previews],
            [
                "scene-workspace",
                "scene-queries",
                "scene-edits",
                "play-mode",
                "preview-sessions",
                "editor-scripting",
                "scripting.csharp-text-language"
            ]
        );
        runtime.Start();
        IEditorInteractionHost actions = runtime.interactions;
        if (!actions.TryGetModule(out IEditorScriptCompilation? scripting))
        {
            throw new InvalidOperationException("Missing Editor scripting service.");
        }

        WaitUntil(() => scripting!.state == EditorScriptCompilationState.Ready);
        GameScene scene = product.scenes.LoadNewSceneAdditive();
        EditorActionResult created = Execute(
            new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [EditorObjectReference.Capture(scene)])
        );
        Execute(
            actions.CreateRequest(
                SceneActionIDs.ADD_COMPONENT,
                new TypeRef(new Guid(ScriptFixture.PROBE_ID)),
                created.objects
            )
        );
        long entered = Stopwatch.GetTimestamp();
        Execute(new EditorActionRequest("play-mode/enter"));
        WaitUntil(() => loop.generation > 0 && File.Exists(fixture.GetTrace(samples)));
        Console.WriteLine(
            JsonSerializer.Serialize(new
            {
                phase = "enter",
                firstMs = Stopwatch.GetElapsedTime(entered, ReadFrame(samples)).TotalMilliseconds
            })
        );

        for (int index = 1; index <= samples; index++)
        {
            Measure(runtime, loop, scripting!, samples + index);
        }
        Execute(new EditorActionRequest("play-mode/exit"));
        WaitUntil(() => loop.generation == 0);

        EditorActionResult Execute(EditorActionRequest request)
        {
            EditorActionResult result = actions.Execute(request);
            if (!result.succeeded) throw new InvalidOperationException(result.message);
            return result;
        }

        void WaitUntil(Func<bool> complete)
        {
            Stopwatch timer = Stopwatch.StartNew();
            while (!complete())
            {
                Tick(runtime, loop);
                EditorQueryResult query = actions.CaptureQuery(new EditorQueryRequest("play-mode/state"));
                if (query.value is not EditorPlayModeSnapshot state)
                {
                    throw new InvalidOperationException(query.message);
                }
                if (state.state == EditorPlayModeState.Failed)
                {
                    throw new InvalidOperationException(state.failure);
                }
                Check(scripting!, timer.Elapsed);
            }
        }
    }

    private void Measure(
        EditorInteractionRuntime runtime,
        EditorPlayModeLoop loop,
        IEditorScriptCompilation scripting,
        int revision
    ) {
        long generation = loop.generation;
        long operation = scripting.progress.operationID;
        ScriptCompilationResult? previous = scripting.lastCompilation;
        long? detected = null;
        long? dispatched = null;
        long? completed = null;
        long? switched = null;
        long? retired = null;
        double? boundary = null;
        double? dispatch = null;
        List<double> frames = [];
        fixture.Begin("play");
        long start = Stopwatch.GetTimestamp();
        fixture.Save(revision);
        while (true)
        {
            Frame frame = Tick(runtime, loop);
            frames.Add(frame.durationMs);
            Check(scripting, Stopwatch.GetElapsedTime(start));
            EditorScriptCompilationProgress progress = scripting.progress;
            if (progress.operationID == operation) continue;

            detected ??= frame.end;
            if (progress.canCancel && dispatched is null)
            {
                dispatched = frame.end;
                dispatch = frame.durationMs;
            }
            if (scripting.lastCompilation == previous) continue;
            completed ??= frame.end;
            if (loop.generation == generation) continue;
            switched ??= frame.end;
            boundary ??= frame.boundaryMs;
            if (m_world!.retirement.IsCompleted)
            {
                m_world.retirement.GetAwaiter().GetResult();
                retired ??= frame.end;
            }
            if (retired.HasValue
                && scripting.state == EditorScriptCompilationState.Ready
                && File.Exists(fixture.GetTrace(revision))
            ) {
                break;
            }
        }

        fixture.Verify(scripting.lastCompilation!);
        Console.WriteLine(
            JsonSerializer.Serialize(new
            {
                phase = "play",
                revision,
                compute = JobResourceManager.instance.GetComputeStatistics(),
                entry = JobResourceManager.instance.GetProcessStatistics(),
                workers = ((IEditorAuthoring)scripting).authoring.workerBudget.GetStatistics(),
                generation = loop.generation,
                detectionMs = Stopwatch.GetElapsedTime(start, detected.Value).TotalMilliseconds,
                queueMs = Stopwatch.GetElapsedTime(detected.Value, dispatched!.Value).TotalMilliseconds,
                dispatchMs = dispatch,
                compilerMs = Stopwatch.GetElapsedTime(dispatched.Value, completed.Value).TotalMilliseconds,
                resultMs = Stopwatch.GetElapsedTime(start, completed.Value).TotalMilliseconds,
                activationMs = Stopwatch.GetElapsedTime(completed.Value, switched.Value).TotalMilliseconds,
                boundaryMs = boundary,
                firstMs = Stopwatch.GetElapsedTime(start, ReadFrame(revision)).TotalMilliseconds,
                retirementMs = Stopwatch.GetElapsedTime(switched.Value, retired.Value).TotalMilliseconds,
                frames
            })
        );
    }

    private Frame Tick(
        EditorInteractionRuntime runtime,
        EditorPlayModeLoop loop
    ) {
        TimeSpan remaining = TimeSpan.FromSeconds(DELTA) - Stopwatch.GetElapsedTime(m_frameStart);
        if (remaining > TimeSpan.Zero)
        {
            Thread.Sleep(remaining);
        }
        m_frameStart = Stopwatch.GetTimestamp();
        loop.Tick(DELTA);
        product.Update(DELTA);
        m_elapsed += DELTA;
        runtime.Update(new EditorFrame(DELTA, m_elapsed, true));
        runtime.Flush();
        long boundary = Stopwatch.GetTimestamp();
        product.DrainFrameBoundary();
        long end = Stopwatch.GetTimestamp();
        TimeSpan elapsed = Stopwatch.GetElapsedTime(m_frameStart, end);
        return new Frame(end, elapsed.TotalMilliseconds, Stopwatch.GetElapsedTime(boundary, end).TotalMilliseconds);
    }

    private void Check(
        IEditorScriptCompilation scripting,
        TimeSpan elapsed
    ) {
        if (scripting.state == EditorScriptCompilationState.Failed || elapsed > TimeSpan.FromSeconds(90))
        {
            throw new InvalidOperationException($"Play failed after {elapsed}. {scripting.progress.status}");
        }
    }

    private long ReadFrame(int revision)
        => long.Parse(File.ReadAllText(fixture.GetTrace(revision)), CultureInfo.InvariantCulture);

    private readonly record struct Frame(
        long end,
        double durationMs,
        double boundaryMs
    );
}

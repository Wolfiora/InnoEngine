using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Project;
using Inno.Scripting.Compiler;

namespace Inno.Benchmark.Scripting;

internal sealed class ScriptFixture(
    EditorProject project,
    bool packages
) {
    internal const string PROBE_ID = "bb636cb1-0401-43ec-8772-a8b86948667e";
    private const string ASSEMBLY = "BenchmarkScripts";

    private readonly HashSet<string> m_generations = new(StringComparer.Ordinal);

    internal void Prepare()
    {
        var definition = new ScriptAssemblyDefinitionAsset(
            ASSEMBLY,
            ScriptAssemblyScope.Runtime,
            packageReferences: packages ? ["Markdig@1.5.1"] : []
        );
        File.WriteAllBytes(Path.Combine(assets, $"{ASSEMBLY}.iasmdef"), project.assets.CreateSourceStore().Encode(definition));
        for (int index = 1; index < 250; index++)
        {
            File.WriteAllText(
                Path.Combine(assets, $"Script{index}.cs"),
                $"public sealed class Script{index} {{ public int value => {index}; }}"
            );
        }
        Save(0);
        project.assets.Rescan();
    }

    internal string GetTrace(int revision) => Path.Combine(project.projectDirectory, $"frame-{revision}.txt");

    internal void Save(int revision)
    {
        string path = JsonSerializer.Serialize(GetTrace(revision));
        string dependency = packages ? "Markdig.Markdown.Parse(string.Empty).Count" : "0";
        File.WriteAllText(Path.Combine(assets, "Probe.cs"), $$"""
            using System.Diagnostics;
            using System.IO;
            using InnoEngine.Reflection;
            using InnoEngine.Scene;

            [StableTypeID("{{PROBE_ID}}")]
            public sealed class Probe : GameBehavior
            {
                private bool m_executed;

                protected override void Update()
                {
                    if (m_executed) return;
                    long timestamp = Stopwatch.GetTimestamp();
                    if ({{dependency}} != 0) throw new InvalidDataException();
                    File.WriteAllText({{path}}, timestamp.ToString());
                    m_executed = true;
                }
            }
            """);
    }

    internal void Compile(int samples)
    {
        Begin("cold");
        string previous = Measure("cold", 0, null);
        int? worker = project.compiler.processID;
        for (int index = 1; index <= samples; index++)
        {
            Begin("unchanged");
            Measure("unchanged", index, previous);
            Begin("edit");
            previous = Measure("edit", index, previous);
            if (project.compiler.processID != worker)
            {
                throw new InvalidOperationException("The resident compiler changed during measurement.");
            }
        }
    }

    internal void Begin(string phase) => Console.WriteLine(JsonSerializer.Serialize(new { begin = phase }));

    internal string Verify(ScriptCompilationResult result)
    {
        if (!result.success || result.outputDirectory is null || project.compiler.processID is null)
        {
            throw new InvalidOperationException($"Resident compilation failed. {string.Join(Environment.NewLine, result.diagnostics)}");
        }
        string assembly = result.runtimeAssemblyPaths.Single(path => Path.GetFileName(path) == $"{ASSEMBLY}.dll");
        if (!File.Exists(assembly) || !File.Exists(Path.ChangeExtension(assembly, ".pdb")))
        {
            throw new InvalidDataException($"Missing assembly or symbols for '{assembly}'.");
        }
        return result.outputDirectory;
    }

    private string assets => Path.Combine(project.projectDirectory, "Assets");

    private string Measure(
        string phase,
        int index,
        string? previous
    ) {
        long start = Stopwatch.GetTimestamp();
        if (phase == "edit")
        {
            Save(index);
            project.assets.Rescan();
        }
        long dispatch = Stopwatch.GetTimestamp();
        Task<ScriptCompilationResult> work = project.compiler.CompileAuthoringGenerationAsync().AsTask();
        string? published = null;
        long? observed = null;
        // Only a new generation has a publication to observe. The result itself bounds late polls.
        if (phase == "edit")
        {
            string root = Path.GetDirectoryName(previous!)!;
            while (!work.IsCompleted)
            {
                published = Directory.EnumerateDirectories(root).FirstOrDefault(path => (
                    !m_generations.Contains(path)
                    && !Path.GetFileName(path).StartsWith('.')
                    && File.Exists(Path.Combine(path, $"{ASSEMBLY}.dll"))
                    && File.Exists(Path.Combine(path, $"{ASSEMBLY}.pdb"))
                ));
                if (published is not null)
                {
                    observed = Stopwatch.GetTimestamp();
                    break;
                }
                Thread.Sleep(1);
            }
        }
        ScriptCompilationResult result = work.GetAwaiter().GetResult();
        long completed = Stopwatch.GetTimestamp();
        string generation = Verify(result);
        m_generations.Add(generation);
        if (published is not null && published != generation)
        {
            throw new InvalidDataException($"Observed publication of a different generation '{published}'.");
        }
        if (phase == "unchanged" ? generation != previous || result.compiledAssemblyNames.Count != 0 : generation == previous)
        {
            throw new InvalidOperationException($"Unexpected generation reuse for {phase} request {index}.");
        }

        long projection = Stopwatch.GetTimestamp();
        project.compiler.GenerateProjectFiles(result);
        Console.WriteLine(
            JsonSerializer.Serialize(new
            {
                phase,
                index,
                worker = project.compiler.processID,
                captureMs = Stopwatch.GetElapsedTime(start, dispatch).TotalMilliseconds,
                compilerMs = Stopwatch.GetElapsedTime(dispatch, completed).TotalMilliseconds,
                resultMs = Stopwatch.GetElapsedTime(start, completed).TotalMilliseconds,
                publishedMs = phase == "edit" ? Stopwatch.GetElapsedTime(start, observed ?? completed).TotalMilliseconds : (double?)null,
                observed = observed.HasValue,
                ideMs = Stopwatch.GetElapsedTime(projection).TotalMilliseconds,
                stages = result.stageTimings.GroupBy(static item => item.stage, StringComparer.Ordinal).ToDictionary(
                    static group => group.Key,
                    static group => group.Sum(static item => item.elapsed.TotalMilliseconds)
                )
            })
        );
        return generation;
    }
}

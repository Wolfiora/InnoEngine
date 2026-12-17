using System;
using Inno.Benchmark.Runner;
using Inno.Benchmark.Services;
using Inno.Core.Input;
using Inno.Editor.Core;
using Inno.Editor.Graph;
using Inno.Editor.Interactions;

namespace Inno.Benchmark.Editor;

/// <summary>
/// Starts the backend-neutral editor interaction runtime without native UI.
/// </summary>
public sealed class EditorHarness : IDisposable
{
    private readonly BenchmarkDirectory m_directory;
    private readonly EditorReloadCoordinator m_reloads = new();
    private readonly GraphModuleSink m_sink = new();

    public EditorHarness()
    {
        this.services = new BenchmarkServices(typeof(EditorHarness).Assembly);
        m_directory = new BenchmarkDirectory("Editor");
        this.context = new EditorContext(root, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        this.runtime = new EditorInteractionRuntime(
            context,
            services.types,
            services.logs,
            [services.types, services.serialization, m_sink, m_reloads],
            moduleIDs: ["graph.documents", "bench.graph.module-probe"]
        );
        runtime.Start();
        this.graphs = m_sink.module ?? throw new InvalidOperationException("Graph editor module did not start.");
    }

    public BenchmarkServices services { get; }
    public string root => m_directory.root;
    public EditorContext context { get; }
    public EditorInteractionRuntime runtime { get; }
    public GraphEditorModule graphs { get; }

    public void Dispose()
    {
        runtime.Dispose();
        services.Dispose();
        m_directory.Dispose();
    }

    public sealed class GraphModuleSink
    {
        internal GraphEditorModule? module { get; set; }
    }

    [EditorModule("bench.graph.module-probe")]
    private sealed class GraphModuleProbe : EditorModule
    {
        protected override void OnStart(EditorContext context)
        {
            GraphModuleSink sink = context.services.Get<GraphModuleSink>();
            sink.module = context.modules.Get<GraphEditorModule>();
        }
    }
}

using System;
using System.Collections.Generic;
using Inno.Adapter.Presentation;
using Inno.Build;
using Inno.Build.Composition;
using Inno.Core.Logging;
using Inno.Editor.Application;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Runtime;
using Inno.Scripting.Compiler;
using Inno.Shell;

namespace Inno.Editor.Interactive;

/// <summary>
/// Supplies product-owned composition to the shared Editor lifecycle without selecting a platform or backend.
/// </summary>
public sealed class EditorLaunchOptions
{
    /// <summary>
    /// Gets the current authoring project location; shared authoring services own its project IO.
    /// </summary>
    public required string projectDirectory { get; init; }

    /// <summary>
    /// Gets the dedicated current-user directory selected by the product for local automation discovery.
    /// </summary>
    public required string automationDiscoveryDirectory { get; init; }

    /// <summary>
    /// Gets explicit keyboard conventions selected by the Editor product.
    /// </summary>
    public required EditorKeyboardPolicy keyboard { get; init; }

    /// <summary>
    /// Gets the borrowed immutable runtime, authoring and presentation provider catalogs.
    /// </summary>
    public required IAuthoringAdapterCatalog adapterCatalog { get; init; }

    /// <summary>
    /// Gets explicit backend, primary-window and rendering policy selected by the product.
    /// </summary>
    public required ShellOptions shell { get; init; }

    /// <summary>
    /// Gets the explicit presentation implementation selected by the product.
    /// </summary>
    public required PresentationBackendID presentation { get; init; }

    /// <summary>
    /// Gets the factory transferring an owner-thread presentation runtime to the Editor.
    /// It receives the active surface context and a function to create the interaction runtime with presentation-owned services.
    /// </summary>
    public required Func<
        IPresentationContext,
        Func<IEnumerable<object>, EditorInteractionRuntime>,
        EditorPresentationRuntime
    >
        createPresentation { get; init; }

    /// <summary>
    /// Gets the layout document supplied by the presentation for newly opened projects.
    /// </summary>
    public string? initialLayoutDocument { get; init; }

    /// <summary>
    /// Gets the scheduling factory. The callback reads the remaining time until the next frame.
    /// </summary>
    public required Func<Func<TimeSpan?>, IShellFrameDriver> createFrameDriver { get; init; }

    /// <summary>
    /// Gets the borrowed immutable publication distribution.
    /// </summary>
    public required BuildDistribution distribution { get; init; }

    /// <summary>
    /// Gets the compiler factory for the Play worker's selected rendering backend.
    /// </summary>
    public GameContentCompilerFactory? createPlayContentCompiler { get; init; }

    /// <summary>
    /// Gets the explicit default game target for new project build settings.
    /// </summary>
    public required BuildTargetID defaultBuildTarget { get; init; }

    /// <summary>
    /// Gets the explicitly selected SDK and build execution host.
    /// </summary>
    public required BuildCompositionContext buildContext { get; init; }

    /// <summary>
    /// Gets the optional script presentation compiler supplied by platform composition.
    /// </summary>
    public IScriptPresentationCompiler? presentationCompiler { get; init; }

    /// <summary>
    /// Gets the explicit installed Support Pack location provided by product composition.
    /// </summary>
    public required string supportPackRoot { get; init; }

    /// <summary>
    /// Gets the factory transferring a newly created metadata-configured engine to the Editor owner.
    /// </summary>
    public required Func<EngineHost> createEngineHost { get; init; }

    /// <summary>
    /// Gets the installed Editor's private execution entry supplied by the product.
    /// </summary>
    public EditorExecutionWorkerLaunch? executionWorker { get; init; }

    /// <summary>
    /// Gets an optional factory transferring each edit or play log sink to its owning session.
    /// </summary>
    public Func<RuntimeSessionKind, LogSessionID, ILogSink>? createSessionLogSink { get; init; }

    /// <summary>
    /// Gets an optional factory transferring one host log sink to the Editor lifetime.
    /// </summary>
    public Func<ILogSink?>? createHostLogSink { get; init; }

    /// <summary>
    /// Gets an optional positive frame limit for bounded product verification.
    /// </summary>
    public int? smokeFrameLimit { get; init; }
}

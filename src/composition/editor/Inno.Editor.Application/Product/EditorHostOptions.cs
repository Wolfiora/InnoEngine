using System;
using System.Collections.Generic;
using Inno.Assets.Pipeline;
using Inno.Build;
using Inno.Editor.Core;
using Inno.Extensibility.Modules;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Application;

/// <summary>
/// Selects the metadata and Edit session services used by the Editor.
/// </summary>
public sealed class EditorHostOptions
{
    /// <summary>
    /// Gets the optional compiler factory for runtime target content used by the Play worker.
    /// </summary>
    public Func<AssetPipeline, EngineHost, IGameContentCompiler>? createPlayContentCompiler { get; init; }

    /// <summary>
    /// Gets the project root for which the host acquires exclusive write ownership.
    /// </summary>
    public required string projectDirectory { get; init; }

    /// <summary>
    /// Gets the explicit SDK executable used by project script compilation.
    /// </summary>
    public required string dotnetHost { get; init; }

    /// <summary>
    /// Gets the optional script presentation compiler supplied by the interactive host.
    /// </summary>
    public IScriptPresentationCompiler? presentationCompiler { get; init; }

    /// <summary>
    /// Gets product-selected keyboard conventions; no operating system is inferred by this host.
    /// </summary>
    public required EditorKeyboardPolicy keyboard { get; init; }

    /// <summary>
    /// Gets the initial layout document supplied by the selected presentation.
    /// </summary>
    public string? initialLayoutDocument { get; init; }

    /// <summary>
    /// Gets the factory transferring a newly configured engine and its module catalog to this host.
    /// </summary>
    public required Func<EngineHost> createEngineHost { get; init; }

    /// <summary>
    /// Gets the installed Editor's private project execution entry when available to this product.
    /// </summary>
    public EditorExecutionWorkerLaunch? executionWorker { get; init; }

    /// <summary>
    /// Gets explicit session subsystem composition. Omitted services remain unavailable rather than selecting hardware.
    /// </summary>
    public Func<RuntimeSession, IReadOnlyList<RuntimeModuleRegistration>> createModules { get; init; } = static _ => [];

    /// <summary>
    /// Creates the fixed platform objects for each local session.
    /// </summary>
    public Func<RuntimeSession, IReadOnlyList<object>> createBackends { get; init; } = static _ => [];

    /// <summary>
    /// Gets a policy transform for the common Edit session before product-owned subsystem bindings are applied.
    /// The default leaves the supplied options unchanged.
    /// </summary>
    public Func<RuntimeSessionOptions, RuntimeSessionOptions> configureEditSession { get; init; } = static options => options;

    /// <summary>
    /// Gets an optional factory that receives the opened project before any session is created and returns product
    /// services added to the Editor module services.
    /// </summary>
    public Func<EditorProjectComposition, IReadOnlyList<object>>? composeServices { get; init; }

    /// <summary>
    /// Gets whether to defer reload activation until the frame owner drains the session's frame boundary.
    /// </summary>
    public bool deferReloadsToFrameBoundary { get; init; }
}

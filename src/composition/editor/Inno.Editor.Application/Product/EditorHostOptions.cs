using System;
using System.Collections.Generic;
using Inno.Build;
using Inno.Editor.Automation;
using Inno.Editor.Core;
using Inno.Editor.PlayMode;
using Inno.Extensibility.Modules;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Application;

/// <summary>
/// Selects the metadata and session services of an editor that does not create a presentation surface.
/// </summary>
public sealed class EditorHostOptions
{
    /// <summary>
    /// Gets the project root for which the host acquires exclusive write ownership.
    /// </summary>
    public required string projectDirectory { get; init; }

    /// <summary>
    /// Gets the explicit SDK executable used by project script compilation.
    /// </summary>
    public required string dotnetHost { get; init; }

    /// <summary>
    /// Gets product-selected keyboard conventions; no operating system is inferred by this host.
    /// </summary>
    public required EditorKeyboardPolicy keyboard { get; init; }

    /// <summary>
    /// Gets the product-selected initial ImGui layout document, or null to use the Core default.
    /// </summary>
    public string? initialLayoutDocument { get; init; }

    /// <summary>
    /// Gets the factory transferring a newly configured engine and its module catalog to this host.
    /// </summary>
    public required Func<EngineHost> createEngineHost { get; init; }

    /// <summary>
    /// Gets the factory transferring each formally compiled script source to the existing reload transaction.
    /// </summary>
    public required Func<ScriptModuleDeployment, IModuleSource> createScriptModuleSource { get; init; }

    /// <summary>
    /// Gets the dedicated current-user endpoint discovery directory, or null to omit local automation transport.
    /// Products may select <see cref="EditorAutomationSessions.defaultDirectory"/>. No endpoint is inferred by shared hosting.
    /// </summary>
    public string? automationDiscoveryDirectory { get; init; }

    /// <summary>
    /// Gets product-selected build defaults; omission leaves build-default editing unavailable.
    /// </summary>
    public BuildSettings? defaultBuildSettings { get; init; }

    /// <summary>
    /// Gets explicit isolated preview composition, or null when this product does not provide preview sessions.
    /// </summary>
    public EditorPreviewOptions? previews { get; init; }

    /// <summary>
    /// Gets optional Play Mode composition; without it the host does not offer Play Mode.
    /// </summary>
    public EditorPlayModeHostOptions? playMode { get; init; }

    /// <summary>
    /// Gets explicit session subsystem composition. Omitted services remain unavailable rather than selecting hardware.
    /// </summary>
    public Func<RuntimeSession, IReadOnlyList<RuntimeSubsystemBinding>> createSubsystems { get; init; } = static _ => [];

    /// <summary>
    /// Gets a policy transform for the common Edit session before product-owned subsystem bindings are applied.
    /// The default leaves the supplied options unchanged.
    /// </summary>
    public Func<RuntimeSessionOptions, RuntimeSessionOptions> configureEditSession { get; init; } = static options => options;

    /// <summary>
    /// Gets an optional factory that receives the opened project before any session is created and returns product
    /// services, such as a windowless rendering host, added to the Editor module services.
    /// </summary>
    public Func<EditorProjectComposition, IReadOnlyList<object>>? composeServices { get; init; }

    /// <summary>
    /// Gets an optional product frame owner that runs each host update inside its frame, such as a rendering frame.
    /// </summary>
    public Action<float, Action>? runFrame { get; init; }
}

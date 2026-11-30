using System;
using Inno.Adapter;
using Inno.Adapter.Presentation;
using Inno.Editor.Core;
using Inno.Extensibility.Modules;
using Inno.Rendering;
using Inno.Runtime;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Application;

/// <summary>
/// Selects the platform services of a windowless Editor that runs the complete default engine without presentation.
/// </summary>
public sealed class EditorHeadlessOptions
{
    /// <summary>
    /// Gets the factory of the platform adapter catalog for one project directory.
    /// </summary>
    public required Func<string, IAuthoringAdapterCatalog> createAdapterCatalog { get; init; }

    /// <summary>
    /// Gets the backend selection of every runtime service.
    /// </summary>
    public required AdapterSelection adapters { get; init; }

    /// <summary>
    /// Gets the platform factory for an owned GPU device without a presentation surface.
    /// </summary>
    public required Func<IRenderDevice> createOffscreenDevice { get; init; }

    /// <summary>
    /// Gets the platform keyboard policy reported by Editor actions.
    /// </summary>
    public required EditorKeyboardPolicy keyboard { get; init; }

    /// <summary>
    /// Gets the factory of the engine host that owns metadata, types and serialization.
    /// </summary>
    public required Func<EngineHost> createEngineHost { get; init; }

    /// <summary>
    /// Gets the factory of the module source of one compiled script deployment in a project directory.
    /// </summary>
    public required Func<string, ScriptModuleDeployment, IModuleSource> createScriptModuleSource { get; init; }
}

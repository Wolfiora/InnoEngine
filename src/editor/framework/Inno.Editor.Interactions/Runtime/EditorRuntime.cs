using System;
using Inno.Editor.Core;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Defines the presentation-independent lifecycle of an editor runtime.
/// </summary>
public abstract class EditorRuntime : IDisposable
{
    /// <summary>
    /// Creates a runtime for the supplied passive context.
    /// </summary>
    /// <param name="context">
    /// The shared editor context.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> is <see langword="null"/>.
    /// </exception>
    protected EditorRuntime(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        this.context = context;
    }

    /// <summary>
    /// Gets the shared passive editor context.
    /// </summary>
    public EditorContext context { get; }

    /// <summary>
    /// Starts the runtime and activates its initial extension generation.
    /// </summary>
    public abstract void Start();

    /// <summary>
    /// Updates the runtime for one editor frame.
    /// </summary>
    /// <param name="frame">
    /// The immutable frame state.
    /// </param>
    public abstract void Update(EditorFrame frame);

    /// <summary>
    /// Stops the runtime and releases active extensions.
    /// </summary>
    public abstract void Dispose();

    /// <summary>
    /// Attaches the runtime-owned lookup used by extension callbacks.
    /// </summary>
    /// <param name="modules">
    /// The generation-aware module lookup.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The supplied lookup is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// This context already has a runtime-owned lookup.
    /// </exception>
    [ScriptingApiIgnore]
    protected void AttachModuleLookup(IEditorModules modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        if (context.moduleLookup is not null)
        {
            throw new InvalidOperationException("The editor context already has an attached module lookup.");
        }
        context.moduleLookup = modules;
    }

    /// <summary>
    /// Releases a runtime's module lookup after its last extension has stopped.
    /// </summary>
    /// <param name="modules">
    /// The lookup owned by this runtime.
    /// </param>
    [ScriptingApiIgnore]
    protected void DetachModuleLookup(IEditorModules modules)
    {
        if (ReferenceEquals(context.moduleLookup, modules))
        {
            context.moduleLookup = null;
        }
    }

    /// <summary>
    /// Advances frame-scoped data and publishes the latest immutable frame.
    /// </summary>
    /// <param name="frame">
    /// The frame to publish.
    /// </param>
    protected void SetFrame(EditorFrame frame)
    {
        context.statistics.AdvanceFrame(frame);
        context.frame = frame;
    }
}

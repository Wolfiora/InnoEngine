using System;
using Inno.Core.Identity;
using Inno.Editor.Core;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Provides contextual state to an editor drop handler.
/// </summary>
public sealed class EditorDropContext
{
    /// <summary>
    /// Creates a managed drop request.
    /// </summary>
    /// <param name="editor">
    /// The shared passive editor context.
    /// </param>
    /// <param name="interactions">
    /// The active interaction entry point.
    /// </param>
    /// <param name="area">
    /// The target interaction area.
    /// </param>
    /// <param name="data">
    /// The active identity-based drag data.
    /// </param>
    /// <param name="source">
    /// The live source resolved from <paramref name="data"/> for this operation only.
    /// </param>
    /// <param name="target">
    /// The managed target object exposed to typed handlers.
    /// </param>
    /// <param name="placement">
    /// The requested position relative to the target.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="editor"/>, <paramref name="interactions"/>, <paramref name="data"/>,
    /// <paramref name="source"/>, or <paramref name="target"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="area"/> is empty.
    /// </exception>
    internal EditorDropContext(
        EditorContext editor,
        EditorInteractions interactions,
        string area,
        EditorDragData data,
        IdentityObject source,
        object target,
        EditorDropPlacement placement = EditorDropPlacement.None
    ) {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        this.editor = editor;
        this.interactions = interactions;
        ArgumentException.ThrowIfNullOrWhiteSpace(area);
        this.area = area;
        this.data = data;
        this.source = source;
        this.target = target;
        this.placement = placement;
    }

    /// <summary>
    /// Gets the shared passive editor context.
    /// </summary>
    public EditorContext editor { get; }

    /// <summary>
    /// Gets the active interaction entry point.
    /// </summary>
    [ScriptingApiIgnore]
    public IEditorInteractionHost interactions { get; }

    /// <summary>
    /// Gets the target interaction area.
    /// </summary>
    public string area { get; }

    /// <summary>
    /// Gets the active managed drag data.
    /// </summary>
    public EditorDragData data { get; }

    /// <summary>
    /// Gets the live source resolved for this query or delivery operation.
    /// </summary>
    public IdentityObject source { get; }

    /// <summary>
    /// Gets the managed drop target.
    /// </summary>
    public object target { get; }

    /// <summary>
    /// Gets the requested placement relative to the target.
    /// </summary>
    public EditorDropPlacement placement { get; }
}

/// <summary>
/// Provides strongly typed source and target values to a drop operation.
/// </summary>
/// <typeparam name="TSource">
/// The managed drag-source type.
/// </typeparam>
/// <typeparam name="TTarget">
/// The managed drop-target type.
/// </typeparam>
public sealed class EditorDropContext<TSource, TTarget>
    where TSource : class
    where TTarget : class
{
    internal EditorDropContext(
        EditorDropContext context,
        TSource source,
        TTarget target
    ) {
        this.untyped = context;
        this.source = source;
        this.target = target;
    }

    /// <summary>
    /// Gets the untyped drop context.
    /// </summary>
    public EditorDropContext untyped { get; }

    /// <summary>
    /// Gets the active editor context.
    /// </summary>
    public EditorContext editor => untyped.editor;

    /// <summary>
    /// Gets the active interaction entry point.
    /// </summary>
    [ScriptingApiIgnore]
    public IEditorInteractionHost interactions => untyped.interactions;

    /// <summary>
    /// Gets the interaction area.
    /// </summary>
    public string area => untyped.area;

    /// <summary>
    /// Gets the typed drag source.
    /// </summary>
    public TSource source { get; }

    /// <summary>
    /// Gets the typed drop target.
    /// </summary>
    public TTarget target { get; }

    /// <summary>
    /// Gets the requested placement.
    /// </summary>
    public EditorDropPlacement placement => untyped.placement;
}

using System;
using Avalonia.Controls;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Creates an Avalonia control when an Editor panel opens.
/// </summary>
/// <typeparam name="TView">
/// An Avalonia control type owned by the presentation assembly.
/// </typeparam>
public abstract class AvaloniaViewPanel<TView> : AvaloniaEditorPanel
    where TView : class
{
    /// <summary>
    /// Creates a panel for the specified Avalonia view type.
    /// </summary>
    protected AvaloniaViewPanel() {}

    /// <summary>
    /// Creates the unparented control for the current visible interval.
    /// </summary>
    /// <param name="context">
    /// The current Editor context for shared actions, queries, and services.
    /// </param>
    /// <returns>
    /// An Avalonia control owned by this interval.
    /// </returns>
    protected abstract TView CreateView(EditorContext context);

    internal sealed override Control CreateControl(EditorContext context)
        => CreateView(context) as Control
           ?? throw new InvalidOperationException($"Panel view '{typeof(TView).FullName}' must be an Avalonia control.");
}

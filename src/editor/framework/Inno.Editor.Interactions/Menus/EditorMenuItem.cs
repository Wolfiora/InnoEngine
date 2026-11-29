using System;
using System.Collections.Generic;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Represents one immutable contextual menu node.
/// </summary>
public sealed class EditorMenuItem
{
    /// <summary>
    /// Creates an immutable leaf or submenu node in a resolved menu model.
    /// </summary>
    /// <param name="label">
    /// The visible contextual label of the node.
    /// </param>
    /// <param name="actionID">
    /// The leaf action identifier, or an empty string for a structural submenu.
    /// </param>
    /// <param name="order">
    /// The stable ordering value among sibling nodes.
    /// </param>
    /// <param name="separatorBefore">
    /// Whether a visual separator should precede this node.
    /// </param>
    /// <param name="availability">
    /// The resolved execution availability shared with automation clients.
    /// </param>
    /// <param name="presentation">
    /// The resolved contextual visibility, check state, and label.
    /// </param>
    /// <param name="children">
    /// The immutable child nodes for a submenu.
    /// </param>
    /// <param name="argument">
    /// The optional value forwarded when the leaf action executes.
    /// </param>
    internal EditorMenuItem(
        string label,
        string actionID,
        int order,
        bool separatorBefore,
        EditorActionAvailability availability,
        EditorActionPresentation presentation,
        IReadOnlyList<EditorMenuItem>? children = null,
        object? argument = null
    ) {
        this.label = label ?? string.Empty;
        this.actionID = actionID ?? string.Empty;
        this.order = order;
        this.separatorBefore = separatorBefore;
        this.availability = availability;
        this.presentation = presentation;
        this.children = children ?? [];
        this.argument = argument;
    }

    /// <summary>
    /// Gets the visible node label.
    /// </summary>
    public string label { get; }

    /// <summary>
    /// Gets the stable action identifier consumed by a presentation backend.
    /// </summary>
    [ScriptingApiIgnore]
    public string actionID { get; }

    /// <summary>
    /// Gets the stable ordering value.
    /// </summary>
    public int order { get; }

    /// <summary>
    /// Gets whether a separator precedes this node.
    /// </summary>
    public bool separatorBefore { get; }

    /// <summary>
    /// Gets whether the leaf action can execute and the refusal reason shared with automation clients.
    /// </summary>
    public EditorActionAvailability availability { get; }

    /// <summary>
    /// Gets the contextual visibility, check state, and label.
    /// </summary>
    public EditorActionPresentation presentation { get; }

    /// <summary>
    /// Gets child menu nodes.
    /// </summary>
    public IReadOnlyList<EditorMenuItem> children { get; }

    /// <summary>
    /// Gets the generation-local action argument consumed by a presentation backend.
    /// </summary>
    [ScriptingApiIgnore]
    public object? argument { get; }
}

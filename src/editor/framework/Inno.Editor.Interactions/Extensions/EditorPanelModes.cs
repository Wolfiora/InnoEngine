using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Identifies the editor modes in which a panel can open its interactive content.
/// </summary>
[Flags]
public enum EditorPanelModes
{
    /// <summary>
    /// The authoring world is presented.
    /// </summary>
    Edit = 1,

    /// <summary>
    /// The Play world is presented, including while paused.
    /// </summary>
    Play = 2
}

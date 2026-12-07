using System;
using System.Collections.Generic;
using Inno.Scripting.Api;

namespace Inno.Editor.Core;

/// <summary>
/// Describes the controls for one visible interval of a script view.
/// </summary>
public sealed class EditorPanelContent
{
    private readonly List<(string text, Action? click)> m_items = [];
    private readonly Queue<Action> m_callbacks = new();
    private bool m_complete;
    private bool m_retired;

    /// <summary>
    /// Creates a content builder owned by the active Editor presentation.
    /// </summary>
    [ScriptingApiIgnore]
    public EditorPanelContent() {}

    /// <summary>
    /// Adds a text label.
    /// </summary>
    /// <param name="text">
    /// The text to display.
    /// </param>
    public void AddLabel(string text)
    {
        EnsureBuilding();
        ArgumentNullException.ThrowIfNull(text);
        m_items.Add((text, null));
    }

    /// <summary>
    /// Adds a button that queues its callback for the next presentation frame.
    /// </summary>
    /// <param name="label">
    /// The button's caption.
    /// </param>
    /// <param name="clicked">
    /// The callback to run while this visible interval is still active.
    /// </param>
    public void AddButton(
        string label,
        Action clicked
    ) {
        EnsureBuilding();
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(clicked);
        m_items.Add((label, clicked));
    }

    /// <summary>
    /// Presents the completed content in display order. Retired content presents no controls.
    /// </summary>
    /// <param name="addLabel">
    /// Creates a label in the presentation.
    /// </param>
    /// <param name="addButton">
    /// Creates a button and binds its visible interval's activation.
    /// </param>
    [ScriptingApiIgnore]
    public void Present(
        Action<string> addLabel,
        Action<string, Action> addButton
    ) {
        ArgumentNullException.ThrowIfNull(addLabel);
        ArgumentNullException.ThrowIfNull(addButton);
        if (m_retired)
        {
            return;
        }
        if (!m_complete)
        {
            throw new InvalidOperationException("Editor content is still being built.");
        }

        for (int index = 0; index < m_items.Count; index++)
        {
            (string text, Action? click) = m_items[index];
            if (click is null)
            {
                addLabel(text);
            }
            else
            {
                int itemIndex = index;
                addButton(text, () => QueueClick(itemIndex));
            }
        }
    }

    /// <summary>
    /// Completes building so the owner can present the controls.
    /// </summary>
    [ScriptingApiIgnore]
    public void Complete() => m_complete = true;

    /// <summary>
    /// Runs the current visible interval's queued callbacks on the Editor owner thread.
    /// </summary>
    [ScriptingApiIgnore]
    public void Advance()
    {
        while (m_callbacks.TryDequeue(out Action? callback))
        {
            callback();
        }
    }

    /// <summary>
    /// Releases controls and callbacks and prevents any further activation.
    /// </summary>
    [ScriptingApiIgnore]
    public void Retire()
    {
        m_retired = true;
        m_items.Clear();
        m_callbacks.Clear();
    }

    private void EnsureBuilding()
    {
        ObjectDisposedException.ThrowIf(m_retired, this);
        if (m_complete)
        {
            throw new InvalidOperationException("Editor content can only be added while the view is opening.");
        }
    }

    private void QueueClick(int itemIndex)
    {
        if (!m_retired && m_items[itemIndex].click is { } click)
        {
            m_callbacks.Enqueue(click);
        }
    }
}

using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes the controls for one visible interval of a script view.
/// </summary>
public sealed class EditorPanelContent
{
    private readonly List<ContentItem> m_items = [];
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
        m_items.Add(new LabelItem(text));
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
        m_items.Add(new ButtonItem(label, clicked));
    }

    /// <summary>
    /// Adds a field for a persistent asset reference. Only assets assignable to
    /// <typeparamref name="TAsset"/> and visible from the reference owner can be selected.
    /// </summary>
    /// <typeparam name="TAsset">
    /// The declared asset type accepted by the field.
    /// </typeparam>
    /// <param name="label">
    /// The field's caption.
    /// </param>
    /// <param name="token">
    /// The current <c>asset/{persistentID}/{typeID}</c> reference, or <see langword="null"/>.
    /// </param>
    /// <param name="changed">
    /// Receives the selected reference, or <see langword="null"/> when cleared,
    /// on the Editor owner thread during this visible interval.
    /// </param>
    /// <param name="owner">
    /// The source holding the reference. Omit this for the view's default scope.
    /// </param>
    public void AddAssetReference<TAsset>(
        string label,
        string? token,
        Action<string?> changed,
        AssetPath? owner = null
    ) where TAsset : AssetObject
    {
        EnsureBuilding();
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(changed);
        if (owner is { isValid: false })
        {
            throw new ArgumentException("The reference owner must be a valid asset path.", nameof(owner));
        }
        m_items.Add(new AssetReferenceItem(label, typeof(TAsset), owner, token, changed));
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
    ) => Present(addLabel, addButton, static (
        _,
        _,
        _,
        _,
        _
    ) => {});

    /// <summary>
    /// Presents the completed content, including asset reference fields.
    /// </summary>
    /// <param name="addLabel">
    /// Creates a label in the presentation.
    /// </param>
    /// <param name="addButton">
    /// Creates a button and binds its activation.
    /// </param>
    /// <param name="addAssetReference">
    /// Creates a field from its label, declared type, owner, current token and assignment callback.
    /// </param>
    [ScriptingApiIgnore]
    public void Present(
        Action<string> addLabel,
        Action<string, Action> addButton,
        Action<string, Type, AssetPath?, string?, Action<string?>> addAssetReference
    ) {
        ArgumentNullException.ThrowIfNull(addLabel);
        ArgumentNullException.ThrowIfNull(addButton);
        ArgumentNullException.ThrowIfNull(addAssetReference);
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
            int itemIndex = index;
            switch (m_items[index])
            {
                case LabelItem label:
                    addLabel(label.text);
                    break;
                case ButtonItem button:
                    addButton(button.text, () => QueueClick(itemIndex));
                    break;
                case AssetReferenceItem field:
                    addAssetReference(field.text, field.assetType, field.owner, field.token, value => QueueAssetChange(itemIndex, value));
                    break;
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

    internal bool hasItems => m_items.Count != 0;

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
        if (!m_retired && m_items[itemIndex] is ButtonItem button)
        {
            m_callbacks.Enqueue(button.click);
        }
    }

    private void QueueAssetChange(
        int itemIndex,
        string? value
    ) {
        if (!m_retired && m_items[itemIndex] is AssetReferenceItem field)
        {
            m_callbacks.Enqueue(() => field.changed(value));
        }
    }

    private abstract record ContentItem(string text);

    private sealed record LabelItem(string text) : ContentItem(text);

    private sealed record ButtonItem(
        string text,
        Action click
    ) : ContentItem(text);

    private sealed record AssetReferenceItem(
        string text,
        Type assetType,
        AssetPath? owner,
        string? token,
        Action<string?> changed
    ) : ContentItem(text);
}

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
    private readonly List<Action> m_unmount = [];
    private EditorActionResult? m_preview;
    private bool m_complete;
    private bool m_retired;

    /// <summary>
    /// Creates a content builder owned by the active Editor presentation.
    /// </summary>
    [ScriptingApiIgnore]
    public EditorPanelContent() {}

    /// <summary>
    /// Gets the selected native document type requested by the panel.
    /// </summary>
    [ScriptingApiIgnore]
    public Guid assetEditorTypeID { get; internal set; }

    /// <summary>
    /// Gets whether a property drawer should be presented as a full-width section.
    /// </summary>
    [ScriptingApiIgnore]
    public bool isPropertySection { get; private set; }

    /// <summary>
    /// Presents this property drawer as a section titled by the host instead of an inline property row.
    /// </summary>
    public void UsePropertySection()
    {
        EnsureBuilding();
        isPropertySection = true;
    }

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
    /// Places an existing host property row in a custom scene Inspector layout.
    /// </summary>
    /// <param name="propertyName">
    /// The exact, case-sensitive name of a property on the inspected target, not its display label.
    /// </param>
    /// <remarks>
    /// The host keeps ownership of the field, registered drawer, validation and edit history.
    /// Hidden or unknown properties and presentations without host property rows are omitted.
    /// </remarks>
    public void AddPropertyRow(string propertyName)
    {
        EnsureBuilding();
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        m_items.Add(new PropertyRowItem(propertyName));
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
    ) where TAsset : AssetObject => AddAssetReference(typeof(TAsset), label, token, changed, owner);

    /// <summary>
    /// Adds an asset picker with a resolved host contract.
    /// </summary>
    /// <param name="type">
    /// Engine asset type required for selection.
    /// </param>
    /// <param name="label">
    /// The field caption.
    /// </param>
    /// <param name="token">
    /// The initial stable token.
    /// </param>
    /// <param name="changed">
    /// The owner thread callback for this interval.
    /// </param>
    /// <param name="owner">
    /// Optional referencing source.
    /// </param>
    [ScriptingApiIgnore]
    public void AddAssetReference(
        Type type,
        string label,
        string? token,
        Action<string?> changed,
        AssetPath? owner = null
    ) {
        EnsureBuilding();
        if (!typeof(AssetObject).IsAssignableFrom(type))
        {
            throw new ArgumentException("An asset contract is required.", nameof(type));
        }
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(changed);
        if (owner is { isValid: false })
        {
            throw new ArgumentException("The reference owner must be a valid asset path.", nameof(owner));
        }
        m_items.Add(new AssetReferenceItem(label, type, owner, token, changed));
    }

    /// <summary>
    /// Adds a view for the active presentation. Unsupported presentations omit the view.
    /// </summary>
    /// <typeparam name="TView">
    /// The presentation's view type.
    /// </typeparam>
    /// <param name="create">
    /// Creates a new unparented view for this visible interval. Submit edits through the supplied
    /// dispatcher so the host can reject callbacks after retirement and track draft changes.
    /// </param>
    /// <remarks>
    /// The host unmounts the view and disposes it if it implements <see cref="IDisposable"/>.
    /// Create the view and submit edits on the Editor owner thread.
    /// </remarks>
    public void AddView<TView>(Func<Action<Action>, TView> create)
        where TView : class
    {
        EnsureBuilding();
        ArgumentNullException.ThrowIfNull(create);
        m_items.Add(new ViewItem(typeof(TView), submit => create(submit)));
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
    ) => Present(addLabel, addButton, addAssetReference, null);

    /// <summary>
    /// Presents completed content with optional support for host-owned custom views.
    /// </summary>
    /// <param name="addLabel">
    /// Creates a label.
    /// </param>
    /// <param name="addButton">
    /// Creates a button and binds its queued activation.
    /// </param>
    /// <param name="addAssetReference">
    /// Creates an asset reference field.
    /// </param>
    /// <param name="mountView">
    /// Checks the declared view type before invoking its factory, mounts the created view,
    /// and returns an unmount callback. Return null for unsupported types.
    /// </param>
    /// <param name="addPropertyRow">
    /// Places a named row from the current target's host properties, when supported.
    /// </param>
    [ScriptingApiIgnore]
    public void Present(
        Action<string> addLabel,
        Action<string, Action> addButton,
        Action<string, Type, AssetPath?, string?, Action<string?>> addAssetReference,
        Func<Type, Func<Action<Action>, object>, Action<Action>, Action?>? mountView,
        Action<string>? addPropertyRow = null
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
                case ViewItem view when mountView is not null:
                    if (mountView(view.type, view.create, QueueEdit) is { } unmount)
                    {
                        m_unmount.Add(unmount);
                    }
                    break;
                case PropertyRowItem property:
                    addPropertyRow?.Invoke(property.text);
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
        if (!isCurrent)
        {
            return;
        }
        if (m_preview?.completion is { IsCompleted: true } completion)
        {
            m_preview = null;
            EditorActionResult result = completion.GetAwaiter().GetResult();
            if (!result.succeeded)
            {
                throw new InvalidOperationException(result.message);
            }
        }
        while (isCurrent && m_callbacks.TryDequeue(out Action? callback))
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
        checkCurrentBinding = null;
        m_preview = null;
        m_items.Clear();
        m_callbacks.Clear();
        Action[] unmount = m_unmount.ToArray();
        m_unmount.Clear();
        List<Exception>? failures = null;
        foreach (Action release in unmount)
        {
            try
            {
                release();
            }
            catch (Exception exception)
            {
                (failures ??= []).Add(exception);
            }
        }
        if (failures is not null)
        {
            throw new AggregateException("Editor views could not be retired.", failures);
        }
    }

    internal bool hasItems => m_items.Count != 0 || assetEditorTypeID != Guid.Empty;

    internal Func<bool>? checkCurrentBinding { private get; set; }

    internal bool isCurrent => !m_retired && checkCurrentBinding?.Invoke() != false;

    internal void StartPreview(
        IEditorActions actions,
        EditorActionRequest request
    ) {
        EnsureBuilding();
        EditorActionClient client = actions.CreateClient();
        m_unmount.Add(client.Dispose);
        EditorActionResult result = client.Execute(request);
        if (!result.succeeded && result.completion is null)
        {
            throw new InvalidOperationException(result.message);
        }
        m_preview = result;
    }

    private void QueueEdit(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!m_retired)
        {
            m_callbacks.Enqueue(action);
        }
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

    private sealed record PropertyRowItem(string text) : ContentItem(text);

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

    private sealed record ViewItem(
        Type type,
        Func<Action<Action>, object> create
    ) : ContentItem(string.Empty);
}

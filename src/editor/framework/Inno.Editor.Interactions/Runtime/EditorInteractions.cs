using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Provides the single presentation-independent entry point for editor actions, menus, selection, focus, and drag-and-drop.
/// </summary>
internal sealed partial class EditorInteractions : IEditorInteractionHost
{
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly EditorContext m_editor;
    private readonly Dictionary<IdentityDomainID, IdentityAllocator> m_identityDomains;
    private readonly int m_identityOwnerThread = Environment.CurrentManagedThreadId;
    private readonly EditorHistory m_history;
    private readonly EditorDocumentService m_documents;
    private readonly Logger m_log;
    private readonly EditorEventJournal m_journal = new();
    private bool m_identityDomainsRetired;
    private EditorActionRouter? m_actions;
    private EditorExtensionCatalog? m_catalog;
    private EditorMenuCatalog? m_menus;
    private EditorToolbarCatalog? m_toolbars;
    private EditorDropRouter? m_drops;
    private string m_focusedArea = EditorBuiltInInteractionIDs.GLOBAL_AREA;
    private EditorTargetReference? m_focus;
    private EditorTargetReference[]? m_previousGenerationSelection;
    private EditorTargetReference? m_previousGenerationFocus;
    private EditorTargetReference? m_previousGenerationAnchor;
    private bool m_generationTransitionPrepared;

    internal EditorInteractions(
        EditorContext editor,
        IEnumerable<IdentityAllocator> identityDomains,
        Logger log,
        SerializationRegistry? serialization,
        DiagnosticHub? diagnostics,
        Func<IDisposable>? enterExecution
    ) {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(log);
        m_editor = editor;
        ArgumentNullException.ThrowIfNull(identityDomains);
        m_identityDomains = identityDomains.ToDictionary(static allocator => allocator.domainID);
        m_log = log;
        m_actionSerialization = serialization;
        m_queryDiagnostics = diagnostics;
        m_enterExecution = enterExecution;
        this.selection = new EditorSelectionState(this);
        m_documents = new EditorDocumentService(this, editor);
        m_history = new EditorHistory(
            new EditorHistoryOptions { cacheDirectory = Path.Combine(editor.projectDirectory, "Library", "Editor", "History") },
            log
        );
        m_history.Attach(editor, this);
        events.dispatched += m_journal.Record;
    }

    /// <summary>
    /// Gets Editor lifecycle notifications dispatched synchronously on the owner thread through Core Events.
    /// </summary>
    /// <remarks>
    /// Own and dispose a hub rather than retaining callbacks beyond their extension generation.
    /// </remarks>
    [ScriptingApiIgnore]
    public EventDispatcher events { get; } = new();

    /// <summary>
    /// Gets the shared read-only editor selection state.
    /// </summary>
    public EditorSelectionState selection { get; }

    /// <summary>
    /// Gets the bounded, cursor-ordered journal of completed actions and asynchronous feature state changes.
    /// </summary>
    public IEditorEvents eventJournal => m_journal;

    /// <summary>
    /// Gets the immutable product keyboard policy used by commands and selection controls.
    /// </summary>
    public EditorKeyboardPolicy keyboard => m_editor.keyboard;

    /// <summary>
    /// Gets the transactional Undo and Redo history owned by this editor runtime.
    /// </summary>
    public IEditorHistory history => m_history;

    /// <summary>
    /// Gets the reload-safe document lifetime shared by dedicated asset editors and Inspectors.
    /// </summary>
    public IEditorDocumentService documents => m_documents;

    /// <summary>
    /// Gets the area that most recently received keyboard focus.
    /// </summary>
    public string focusedArea => m_focusedArea;

    /// <summary>
    /// Gets the target associated with the focused area.
    /// </summary>
    public object? focusedTarget => m_focus?.Resolve(this);

    object? IEditorSelectionCoordinator.selectedTarget => selection.selectedTarget;

    /// <summary>
    /// Resolves an active feature module for immediate use in the current Editor callback.
    /// </summary>
    /// <typeparam name="TModule">
    /// The feature module type or an interface implemented by a started module; host services are not searched.
    /// </typeparam>
    /// <param name="module">
    /// The started, non-quarantined module, or null when unavailable.
    /// </param>
    /// <returns>
    /// True when the active generation supplies the requested module.
    /// </returns>
    /// <remarks>
    /// Do not retain the result across callbacks or generation changes. Candidate modules are never exposed.
    /// </remarks>
    public bool TryGetModule<TModule>(out TModule? module)
        where TModule : class
    {
        if (m_catalog is not null)
        {
            return m_catalog.TryGetModule(out module);
        }
        module = null;
        return false;
    }

    /// <inheritdoc/>
    public IReadOnlyList<EditorModuleInfo> DescribeModules() => m_catalog?.DescribeModules() ?? [];

    /// <inheritdoc/>
    public IReadOnlyList<(string id, string name, bool isBuiltIn, string? pluginID)> GetModuleDeclarations()
        => m_catalog?.GetModuleDeclarations() ?? [];

    /// <inheritdoc/>
    public EditorModule? FindModule(string id) => m_catalog?.FindModule(id);

    /// <inheritdoc/>
    public IEditorTextLanguageProvider? FindTextLanguage(
        string languageID,
        out string? displayName
    ) {
        displayName = null;
        return string.IsNullOrEmpty(languageID) ? null : m_catalog?.FindTextLanguage(languageID, out displayName);
    }

    /// <inheritdoc/>
    public void NotifyModuleConfigurationChanged(EditorModule module) => module.ConfigurationChanged(m_editor);

    /// <summary>
    /// Starts an isolated temporary Undo and Redo branch while retaining the current editing branch.
    /// </summary>
    /// <returns>
    /// A scope that restores the retained history branch when disposed.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown during an Undo, Redo, transaction, or another isolated branch.
    /// </exception>
    /// <remarks>
    /// Disposing the returned scope releases every temporary operation and restores the retained branch.
    /// This host-level boundary is intended for transient editor sessions such as Play Mode.
    /// </remarks>
    [ScriptingApiIgnore]
    public IDisposable BeginHistoryIsolation() => m_history.BeginIsolation();

    /// <summary>
    /// Gets immutable discovery metadata for the active, available panels.
    /// </summary>
    /// <returns>
    /// Current panel declarations; the snapshot contains no panel or extension instances.
    /// </returns>
    public IReadOnlyList<EditorPanelAttribute> GetPanelDeclarations() => m_catalog?.GetPanelDeclarations() ?? [];

    /// <summary>
    /// Gets active panel declarations compatible with the requested presentation.
    /// </summary>
    /// <typeparam name="TPanel">
    /// The panel base type supported by the presentation.
    /// </typeparam>
    /// <returns>
    /// Declarations for matching, non-quarantined panels, without extension instances.
    /// </returns>
    [ScriptingApiIgnore]
    public IReadOnlyList<EditorPanelAttribute> GetPanelDeclarations<TPanel>()
        where TPanel : EditorPanel
            => m_catalog?.GetPanelDeclarations<TPanel>() ?? [];

    /// <summary>
    /// Reads whether one available panel is currently open.
    /// </summary>
    /// <param name="panelID">
    /// The stable panel identity.
    /// </param>
    /// <param name="isOpen">
    /// Receives the open state, or false when the panel is unavailable.
    /// </param>
    /// <returns>
    /// True when the current generation contains the requested available panel.
    /// </returns>
    public bool TryGetPanelState(
        string panelID,
        out bool isOpen
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(panelID);
        isOpen = false;
        return m_catalog?.TryGetPanelState(panelID, out isOpen, out _) == true;
    }

    /// <summary>
    /// Creates a lightweight interaction handle for one area and optional target.
    /// </summary>
    /// <param name="area">
    /// The stable interaction area.
    /// </param>
    /// <param name="target">
    /// The optional object represented by the area.
    /// </param>
    /// <returns>
    /// A lightweight interaction handle.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="area"/> is empty.
    /// </exception>
    public EditorInteraction For(
        string area,
        object? target = null
    ) => new(this, area, target);

    /// <summary>
    /// Captures the current selection when it contains the primary target, otherwise captures that target alone.
    /// </summary>
    /// <param name="area">
    /// The presentation area collecting the explicit operation targets.
    /// </param>
    /// <param name="target">
    /// The primary target used for action dispatch.
    /// </param>
    /// <returns>
    /// A synchronous borrowed handle; queued execution captures identities instead of retaining these objects.
    /// </returns>
    public EditorInteraction ForSelection(
        string area,
        object? target
    ) {
        EnsureActionOwner();
        return new EditorInteraction(this, area, target, CaptureSelectionTargets(target));
    }

    /// <summary>
    /// Replaces the editor selection after notifying owners to finish transient edits.
    /// </summary>
    /// <param name="target">
    /// The target to select, or <see langword="null"/> to clear the selection.
    /// </param>
    public void SetSelection(object? target)
    {
        PrepareOperation();
        if (target is null)
        {
            selection.Clear();
        }
        else
        {
            selection.Select(target);
        }
    }

    /// <summary>
    /// Replaces the ordered selection; duplicates are removed and the final target becomes primary.
    /// </summary>
    /// <param name="targets">
    /// Registered objects resolved for the current callback.
    /// </param>
    /// <param name="anchor">
    /// The range anchor, or null to use the first selected target.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The target collection or one member is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A target has no live identity registration.
    /// </exception>
    public void SetSelection(
        IEnumerable<IdentityObject> targets,
        IdentityObject? anchor
    ) {
        PrepareOperation();
        selection.Replace(targets, anchor);
    }

    /// <summary>
    /// Submits the shared toggle action while preserving the existing range anchor.
    /// </summary>
    /// <param name="target">
    /// A currently registered selection target.
    /// </param>
    /// <returns>
    /// The shared action result; rejected execution preserves the selection.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The target is null.
    /// </exception>
    public EditorActionResult ToggleSelection(IdentityObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return For(EditorBuiltInInteractionIDs.GLOBAL_AREA, target).Execute(EditorBuiltInInteractionIDs.TOGGLE_SELECTION);
    }

    /// <summary>
    /// Captures visible range parameters and submits the shared selection action for presentation input.
    /// </summary>
    /// <param name="orderedTargets">
    /// Runtime identities in the current visible sort and filter order, resolved through Core Identity only when selected.
    /// </param>
    /// <param name="target">
    /// The clicked range endpoint, which becomes primary.
    /// </param>
    /// <param name="additive">
    /// Whether to preserve existing members outside the selected range.
    /// </param>
    /// <returns>
    /// The shared action result after pending presentation edits finish and the explicit range is captured.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The visible targets or endpoint is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The endpoint is not in the visible target order.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A range identity is unavailable; the current selection remains unchanged.
    /// </exception>
    public EditorActionResult SelectRange(
        IReadOnlyList<RuntimeIdentity> orderedTargets,
        IdentityObject target,
        bool additive = false
    ) {
        ArgumentNullException.ThrowIfNull(orderedTargets);
        ArgumentNullException.ThrowIfNull(target);
        PreparePresentationAction();
        EditorSelectionSnapshot snapshot = GetSelection();
        var values = new List<object>(orderedTargets.Count);
        int endpoint = -1;
        int anchor = -1;
        for (int index = 0; index < orderedTargets.Count; index++)
        {
            RuntimeIdentity identity = orderedTargets[index];
            if (!TryResolveIdentity(identity, out IdentityObject? value) || value is null)
            {
                throw new InvalidOperationException("The visible selection range contains an unavailable identity.");
            }
            values.Add(value);
            if (ReferenceEquals(value, target))
            {
                endpoint = index;
            }
            if (identity == snapshot.anchor)
            {
                anchor = index;
            }
        }
        if (endpoint < 0)
        {
            throw new ArgumentException("The selection endpoint is not in the visible order.", nameof(target));
        }
        var range = new EditorSelectionRange
        {
            endpointIndex = endpoint,
            anchorIndex = anchor < 0 ? endpoint : anchor,
            additive = additive,
            selectionVersion = snapshot.version
        };
        return new EditorInteraction(this, EditorBuiltInInteractionIDs.GLOBAL_AREA, target, values)
            .Execute(EditorBuiltInInteractionIDs.SELECT_RANGE, range);
    }

    /// <summary>
    /// Resolves the live source for an active runtime identity.
    /// </summary>
    /// <param name="identity">
    /// The domain-qualified runtime identity carried by the drag protocol.
    /// </param>
    /// <param name="source">
    /// The currently registered drag source when resolution succeeds.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the identity is active and resolves to a live source; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryGetDragSource(
        RuntimeIdentity identity,
        out IdentityObject? source
    ) => drops.TryGetSource(identity, out source);

    /// <summary>
    /// Gets the active drag identity used to select the matching native payload domain.
    /// </summary>
    /// <param name="identity">
    /// The active runtime identity when one remains valid.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a live drag source exists; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryGetActiveDragIdentity(out RuntimeIdentity identity) => drops.TryGetActiveIdentity(out identity);

    /// <summary>
    /// Makes a temporary Core identity domain available to selection, focus and drag resolution.
    /// </summary>
    /// <param name="allocator">
    /// The borrowed allocator owned by the temporary runtime session.
    /// </param>
    /// <returns>
    /// A routing lease; retire it after restoring Edit selection and before releasing the session.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The allocator is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The domain is already registered or the caller is not the owner thread.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The interaction runtime has retired its identity routing.
    /// </exception>
    [ScriptingApiIgnore]
    public IDisposable RegisterIdentityDomain(IdentityAllocator allocator)
    {
        ArgumentNullException.ThrowIfNull(allocator);
        EnsureOwnerThread();
        ObjectDisposedException.ThrowIf(m_identityDomainsRetired, this);
        if (!m_identityDomains.TryAdd(allocator.domainID, allocator))
        {
            throw new InvalidOperationException("The Editor identity domain is already registered.");
        }
        return new IdentityDomainLease(this, allocator.domainID);
    }

    /// <summary>
    /// Resolves a domain-qualified runtime identity through the Editor's complete identity-domain set.
    /// </summary>
    /// <param name="identity">
    /// Runtime identity captured from a live Editor target.
    /// </param>
    /// <param name="target">
    /// Receives the current live object, or <see langword="null"/> when its domain or generation is unavailable.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the exact identity resolves in its owning domain.
    /// </returns>
    [ScriptingApiIgnore]
    public bool TryResolveIdentity(
        RuntimeIdentity identity,
        out IdentityObject? target
    ) {
        target = m_identityDomains.TryGetValue(identity.domainID, out IdentityAllocator? allocator)
                 ? allocator.Get<IdentityObject>(identity)
                 : null;
        return target is not null;
    }

    /// <summary>
    /// Resolves a persistent identity through one explicitly selected Editor identity domain.
    /// </summary>
    /// <param name="domainID">
    /// Identity domain that owns the object and any replacement generation.
    /// </param>
    /// <param name="persistentID">
    /// Stable object identity to resolve inside that domain.
    /// </param>
    /// <param name="target">
    /// Receives the current live object, or <see langword="null"/> when the domain or object is unavailable.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the stable identity resolves in the requested domain.
    /// </returns>
    [ScriptingApiIgnore]
    public bool TryResolveIdentity(
        IdentityDomainID domainID,
        Guid persistentID,
        out IdentityObject? target
    ) {
        target = persistentID != Guid.Empty && m_identityDomains.TryGetValue(domainID, out IdentityAllocator? allocator)
                 ? allocator.Get<IdentityObject>(persistentID)
                 : null;
        return target is not null;
    }

    internal EditorHistory historyHost => m_history;

    internal EditorActionAvailability GetPanelActionAvailability(string panelID)
    {
        if (m_catalog is null || !m_catalog.TryGetPanelState(panelID, out _, out bool closing))
        {
            return EditorActionAvailability.Unavailable("This host does not provide the requested panel.");
        }
        return closing
               ? EditorActionAvailability.Unavailable("The panel's previous visible interval is still retiring.")
               : EditorActionAvailability.available;
    }

    internal EditorActionPresentation GetPanelActionPresentation(
        string panelID,
        bool toggle
    ) => m_catalog is not null && m_catalog.TryGetPanelState(panelID, out bool open, out _)
         ? new EditorActionPresentation(isChecked: toggle && open)
         : EditorActionPresentation.hidden;

    /// <summary>
    /// Toggles one panel in the currently active extension generation.
    /// </summary>
    /// <param name="panelID">
    /// The stable panel identifier to resolve.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when an available panel was found and toggled.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="panelID"/> is empty.
    /// </exception>
    internal bool TogglePanel(string panelID)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(panelID);
        return m_catalog?.TryTogglePanel(panelID) == true;
    }

    /// <summary>
    /// Opens and requests presentation focus for one panel in the active extension generation.
    /// </summary>
    /// <param name="panelID">
    /// The stable panel identifier to resolve.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when an available panel was found.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="panelID"/> is empty.
    /// </exception>
    internal bool OpenPanel(string panelID)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(panelID);
        return m_catalog?.TryOpenPanel(panelID) == true;
    }

    /// <summary>
    /// Closes one panel in the active extension generation without toggling its current state.
    /// </summary>
    /// <param name="panelID">
    /// The stable panel identifier to resolve.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when an available panel was found.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="panelID"/> is empty.
    /// </exception>
    internal bool ClosePanel(string panelID)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(panelID);
        return m_catalog?.TryClosePanel(panelID) == true;
    }

    internal void PrepareOperation()
    {
        if (m_restoringClientEdit
            || m_clientEdit is ClientEdit edit && edit.client == m_invokingClient && edit.id == m_invokingEdit
        ) {
            return;
        }
        events.Emit(new EditorOperationPreparingEvent());
    }

    internal void Attach(EditorExtensionCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        m_catalog = catalog;
        m_actions = new EditorActionRouter(catalog, m_editor, this, m_log);
        m_menus = new EditorMenuCatalog(catalog, m_actions, m_log);
        m_toolbars = new EditorToolbarCatalog(catalog, m_actions);
        m_drops = new EditorDropRouter(catalog, m_identityDomains, m_log);
    }

    internal void Update()
    {
        ResolveGenerationTargets();
        m_history.PumpTransitions();
        m_history.PumpAvailability();
        actions.Flush(m_actionSerialization);
    }

    internal void PrepareGenerationTransition(IEnumerable<EditorModule> modules)
    {
        if (m_actionInvocations != 0)
        {
            throw new InvalidOperationException("An action invocation must finish before replacing the extension generation.");
        }
        if (m_generationTransitionPrepared)
        {
            throw new InvalidOperationException("An interaction generation transition is already active.");
        }
        m_previousGenerationSelection = selection.CaptureReferences();
        m_previousGenerationAnchor = selection.anchorReference;
        m_previousGenerationFocus = m_focus;
        m_generationTransitionPrepared = true;
        m_documents.PrepareGeneration(modules);
        actions.ResetTransientState();
        drops.Cancel();
    }

    internal void RollbackGenerationTransition()
    {
        m_documents.RollbackGeneration();
        actions.ResetTransientState();
        if (m_previousGenerationSelection is not null)
        {
            selection.Restore(m_previousGenerationSelection, m_previousGenerationAnchor);
        }
        m_focus = m_previousGenerationFocus;
        CompleteGenerationTransition();
    }

    internal void CompleteGenerationTransition()
    {
        m_documents.CompleteGeneration();
        actions.InvalidateDiscovery();
        m_menus?.InvalidateDiscovery();
        selection.Rebind();
        m_focus = m_focus?.Rebind(this);
        m_previousGenerationSelection = null;
        m_previousGenerationAnchor = null;
        m_previousGenerationFocus = null;
        m_generationTransitionPrepared = false;
    }

    internal void Shutdown()
    {
        events.dispatched -= m_journal.Record;
        actions.Clear();
        m_menus?.InvalidateDiscovery();
        drops.Cancel();
        m_catalog = null;
        selection.Clear();
        m_focusedArea = EditorBuiltInInteractionIDs.GLOBAL_AREA;
        m_focus = null;
        m_previousGenerationSelection = null;
        m_previousGenerationAnchor = null;
        m_previousGenerationFocus = null;
        m_documents.Shutdown();
        m_history.Dispose();
        m_identityDomains.Clear();
        m_projectedDomains.Clear();
        m_identityDomainsRetired = true;
    }

    internal bool DispatchShortcut(KeyPressedEvent keyEvent)
    {
        object? target = focusedTarget ?? selection.selectedTarget;
        return actions.DispatchShortcut(keyEvent, m_focusedArea, target, CaptureSelectionTargets(target));
    }

    internal void Focus(
        string area,
        object? target
    ) {
        m_focusedArea = area;
        m_focus = target is null ? null : EditorTargetReference.Capture(target);
    }

    internal EditorActionAvailability Query(
        string action,
        string area,
        object? target,
        object? argument,
        IReadOnlyList<object>? targets
    ) => actions.Query(action, CreateActionContext(area, target, argument, targets));

    internal EditorActionPresentation Describe(
        string action,
        string area,
        object? target,
        object? argument,
        IReadOnlyList<object>? targets
    ) => actions.Describe(action, CreateActionContext(area, target, argument, targets));

    internal EditorActionResult Execute(
        string action,
        string area,
        object? target,
        object? argument,
        IReadOnlyList<object>? targets
    ) => actions.Execute(action, CreateActionContext(area, target, argument, targets));

    internal void Enqueue(
        string action,
        string area,
        object? target,
        object? argument,
        IReadOnlyList<object>? targets
    ) => actions.Enqueue(action, CreateActionContext(area, target, argument, targets), m_actionSerialization);

    internal EditorMenuModel BuildMenu(
        string area,
        object? target,
        IReadOnlyList<object>? targets
    ) => menus.Build(new EditorMenuContext(m_editor, this, area, target, targets));

    internal EditorMenuModel BuildCommands(
        string area,
        object? target,
        IReadOnlyList<object>? targets
    ) {
        EditorMenuModel menu = BuildMenu(area, target, targets);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        Collect(menu.items);
        IReadOnlyList<EditorMenuItem> additional = actions.BuildUnplacedCommands(CreateActionContext(area, target, null, targets), placed);
        return new EditorMenuModel([..menu.items, ..additional]);
        void Collect(IReadOnlyList<EditorMenuItem> items)
        {
            foreach (EditorMenuItem item in items)
            {
                if (item.actionID.Length != 0)
                {
                    _ = placed.Add(item.actionID);
                }
                Collect(item.children);
            }
        }
    }

    internal EditorToolbarModel BuildToolbar(
        string area,
        object? target,
        IReadOnlyList<object>? targets
    ) => toolbars.Build(CreateActionContext(area, target, argument: null, targets));

    internal bool TryGetShortcut(
        string action,
        string area,
        object? target,
        out HotKeyGesture gesture
    ) => actions.TryGetShortcut(action, area, target, out gesture);

    internal RuntimeIdentity BeginDrag(
        string area,
        EditorDragData data
    ) {
        if (m_catalog is null)
        {
            throw new InvalidOperationException("Editor interactions are not attached to a runtime.");
        }
        _ = m_catalog.extensions;
        return drops.Begin(new EditorDragContext(m_editor, this, area, data));
    }

    internal EditorDropStatus QueryDrop(
        RuntimeIdentity identity,
        string area,
        object? target,
        EditorDropPlacement placement
    ) {
        if (target is null || !drops.TryGetSource(identity, out IdentityObject? source) || source is null)
        {
            return EditorDropStatus.rejected;
        }
        return drops.Query(
            identity,
            new EditorDropContext(m_editor, this, area, drops.activeDrag!, source, target, placement)
        );
    }

    internal EditorDropResult Drop(
        RuntimeIdentity identity,
        string area,
        object? target,
        EditorDropPlacement placement
    ) {
        if (target is null || !drops.TryGetSource(identity, out IdentityObject? source) || source is null)
        {
            return EditorDropResult.rejected;
        }
        return drops.Drop(
            identity,
            new EditorDropContext(m_editor, this, area, drops.activeDrag!, source, target, placement)
        );
    }

    internal void EndDrag(RuntimeIdentity identity)
    {
        if (drops.activeDrag?.sourceIdentity == identity)
        {
            drops.Cancel();
        }
    }

    internal void EnsureOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != m_identityOwnerThread)
        {
            throw new InvalidOperationException("Editor interactions must execute on the owning thread.");
        }
    }

    private EditorActionRouter actions
        => m_actions ?? throw new InvalidOperationException("Editor interactions are not attached to a runtime.");

    private EditorMenuCatalog menus => m_menus ?? throw new InvalidOperationException("Editor interactions are not attached to a runtime.");
    private EditorDropRouter drops => m_drops ?? throw new InvalidOperationException("Editor interactions are not attached to a runtime.");

    private EditorToolbarCatalog toolbars
        => m_toolbars ?? throw new InvalidOperationException("Editor interactions are not attached to a runtime.");

    private EditorActionContext CreateActionContext(
        string area,
        object? target,
        object? argument,
        IReadOnlyList<object>? targets = null
    ) => new(m_editor, this, area, target, argument, targets, isPresentation: true);

    private IReadOnlyList<object> CaptureSelectionTargets(object? target)
    {
        if (target is null || !selection.Contains(target))
        {
            return Array.AsReadOnly<object>(target is null ? [] : [target]);
        }
        List<object> targets = [];
        selection.CopyTargets(targets);
        return Array.AsReadOnly(targets.Count == selection.count ? targets.ToArray() : []);
    }

    private void ResolveGenerationTargets()
    {
        selection.Rebind();
        m_focus = m_focus?.Rebind(this);
    }

    private sealed class IdentityDomainLease(
        EditorInteractions owner,
        IdentityDomainID domain
    ) : IDisposable
    {
        private EditorInteractions? m_owner = owner;

        /// <inheritdoc/>
        public void Dispose()
        {
            EditorInteractions? active = m_owner;
            if (active is null)
            {
                return;
            }
            active.EnsureOwnerThread();
            active.m_identityDomains.Remove(domain);
            active.m_projectedDomains.Remove(domain);
            m_owner = null;
        }
    }
}

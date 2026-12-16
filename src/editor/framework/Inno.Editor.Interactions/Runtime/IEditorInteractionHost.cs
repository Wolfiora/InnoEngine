using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Editor.Core;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Provides host features and the workbench with the active workspace's interaction services.
/// </summary>
public interface IEditorInteractionHost : IEditorActions, IEditorQueries, IEditorSelectionCoordinator, IEditorHistoryIsolation
{
    /// <summary>
    /// Gets Editor lifecycle notifications dispatched synchronously on the owner thread through Core Events.
    /// </summary>
    /// <remarks>
    /// Own and dispose a hub rather than retaining callbacks beyond their extension generation.
    /// </remarks>
    EventDispatcher events { get; }

    /// <summary>
    /// Gets the shared read-only editor selection state.
    /// </summary>
    EditorSelectionState selection { get; }

    /// <summary>
    /// Gets the bounded, cursor-ordered journal of completed actions and asynchronous feature state changes.
    /// </summary>
    IEditorEvents eventJournal { get; }

    /// <summary>
    /// Gets the immutable product keyboard policy used by commands and selection controls.
    /// </summary>
    EditorKeyboardPolicy keyboard { get; }

    /// <summary>
    /// Gets the transactional Undo and Redo history owned by this editor runtime.
    /// </summary>
    IEditorHistory history { get; }

    /// <summary>
    /// Gets the reload-safe document lifetime shared by dedicated asset editors and Inspectors.
    /// </summary>
    IEditorDocumentService documents { get; }

    /// <summary>
    /// Gets the area that most recently received keyboard focus.
    /// </summary>
    string focusedArea { get; }

    /// <summary>
    /// Gets the target associated with the focused area.
    /// </summary>
    object? focusedTarget { get; }

    /// <summary>
    /// Gets the current generation's available Scene modes in toolbar order.
    /// </summary>
    /// <returns>
    /// Metadata only; this does not lease extension instances.
    /// </returns>
    IReadOnlyList<EditorSceneModeAttribute> GetSceneModes();

    /// <summary>
    /// Updates a viewport's mode when its active scene changes or its previous mode retires.
    /// </summary>
    /// <param name="viewport">
    /// The viewport using this interaction host.
    /// </param>
    /// <param name="activeSceneID">
    /// The active scene's persistent identity, or null if there is no active scene.
    /// </param>
    /// <param name="containsComponent">
    /// A synchronous query of whether the active scene contains a component assignable to a type.
    /// </param>
    /// <returns>
    /// The active mode ID, or null when no eligible mode is installed.
    /// </returns>
    string? UpdateSceneMode(
        EditorSceneViewportSession viewport,
        Guid? activeSceneID,
        Func<Type, bool> containsComponent
    );

    /// <summary>
    /// Activates a mode and remembers it as the explicit choice for this viewport and active scene.
    /// </summary>
    /// <param name="viewport">
    /// The viewport using this interaction host.
    /// </param>
    /// <param name="modeID">
    /// The stable ID of an installed mode.
    /// </param>
    /// <returns>
    /// True if the requested mode is available and active.
    /// </returns>
    bool SelectSceneMode(
        EditorSceneViewportSession viewport,
        string modeID
    );

    /// <summary>
    /// Gets the current generation's tools registered for a Scene mode.
    /// </summary>
    /// <param name="modeID">
    /// The selected mode's stable registration ID.
    /// </param>
    /// <returns>
    /// Compatible tool metadata in toolbar order.
    /// </returns>
    IReadOnlyList<EditorSceneToolAttribute> GetSceneTools(string modeID);

    /// <summary>
    /// Activates a registered Scene mode and leases its session to the viewport.
    /// </summary>
    /// <param name="viewport">
    /// The viewport using this interaction host.
    /// </param>
    /// <param name="modeID">
    /// The selected mode's stable registration ID.
    /// </param>
    /// <returns>
    /// True if the requested mode opened, or false if unavailable.
    /// </returns>
    bool OpenSceneMode(
        EditorSceneViewportSession viewport,
        string modeID
    );

    /// <summary>
    /// Activates or deselects a registered tool compatible with the viewport's mode.
    /// </summary>
    /// <param name="viewport">
    /// The viewport using this interaction host.
    /// </param>
    /// <param name="toolID">
    /// The tool's stable registration ID, or null to clear tool selection.
    /// </param>
    /// <returns>
    /// True if the requested selection was applied.
    /// </returns>
    bool OpenSceneTool(
        EditorSceneViewportSession viewport,
        string? toolID
    );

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
    bool TryGetModule<TModule>(out TModule? module)
        where TModule : class;

    /// <summary>
    /// Captures all external modules, public built-in modules, visible dependencies and exposed services.
    /// </summary>
    /// <returns>
    /// Detached descriptions that cannot retain retiring instances.
    /// </returns>
    IReadOnlyList<EditorModuleInfo> DescribeModules();

    /// <summary>
    /// Lists declarations of started Editor modules.
    /// </summary>
    /// <returns>
    /// Each available module's stable identifier, type name, engine ownership and package ID when supplied by a plugin.
    /// </returns>
    IReadOnlyList<(string id, string name, bool isBuiltIn, string? pluginID)> GetModuleDeclarations();

    /// <summary>
    /// Borrows a started module by its stable identifier for the current host callback.
    /// </summary>
    /// <param name="id">
    /// The declared module identifier.
    /// </param>
    /// <returns>
    /// The started module, or <see langword="null"/> if it is unavailable.
    /// </returns>
    EditorModule? FindModule(string id);

    /// <summary>
    /// Finds a language provider available in the active extension generation.
    /// </summary>
    /// <param name="languageID">
    /// The stable language identifier declared by the provider.
    /// </param>
    /// <param name="displayName">
    /// The provider's presentation name, or null when unavailable.
    /// </param>
    /// <returns>
    /// The active provider, or null when unavailable.
    /// </returns>
    IEditorTextLanguageProvider? FindTextLanguage(
        string languageID,
        out string? displayName
    );

    /// <summary>
    /// Notifies the borrowed module after applying its configuration.
    /// </summary>
    /// <param name="module">
    /// The current started module.
    /// </param>
    void NotifyModuleConfigurationChanged(EditorModule module);

    /// <summary>
    /// Gets immutable discovery metadata for the active, available panels.
    /// </summary>
    /// <returns>
    /// Current panel declarations; the snapshot contains no panel or extension instances.
    /// </returns>
    IReadOnlyList<EditorPanelAttribute> GetPanelDeclarations();

    /// <summary>
    /// Gets active panel declarations compatible with the requested presentation.
    /// </summary>
    /// <typeparam name="TPanel">
    /// The panel base type supported by the presentation.
    /// </typeparam>
    /// <returns>
    /// Declarations for matching, non-quarantined panels, without extension instances.
    /// </returns>
    IReadOnlyList<EditorPanelAttribute> GetPanelDeclarations<TPanel>()
        where TPanel : EditorPanel;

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
    bool TryGetPanelState(
        string panelID,
        out bool isOpen
    );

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
    EditorInteraction For(
        string area,
        object? target = null
    );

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
    EditorInteraction ForSelection(
        string area,
        object? target
    );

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
    void SetSelection(
        IEnumerable<IdentityObject> targets,
        IdentityObject? anchor
    );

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
    EditorActionResult ToggleSelection(IdentityObject target);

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
    EditorActionResult SelectRange(
        IReadOnlyList<RuntimeIdentity> orderedTargets,
        IdentityObject target,
        bool additive = false
    );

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
    bool TryGetDragSource(
        RuntimeIdentity identity,
        out IdentityObject? source
    );

    /// <summary>
    /// Gets the active drag identity used to select the matching native payload domain.
    /// </summary>
    /// <param name="identity">
    /// The active runtime identity when one remains valid.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a live drag source exists; otherwise, <see langword="false"/>.
    /// </returns>
    bool TryGetActiveDragIdentity(out RuntimeIdentity identity);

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
    bool TryResolveIdentity(
        RuntimeIdentity identity,
        out IdentityObject? target
    );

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
    bool TryResolveIdentity(
        IdentityDomainID domainID,
        Guid persistentID,
        out IdentityObject? target
    );

    /// <summary>
    /// Registers exact addresses published by a live projection, without registering live objects.
    /// </summary>
    /// <param name="domain">
    /// The domain reserved for the projected generation.
    /// </param>
    /// <param name="contains">
    /// Tests whether an exact reference still exists in the projection.
    /// </param>
    /// <returns>
    /// The owner-thread lease that retires routing for this domain.
    /// </returns>
    [ScriptingApiIgnore]
    IDisposable RegisterProjectedDomain(
        IdentityDomainID domain,
        Func<EditorObjectReference, bool> contains
    );

    /// <summary>
    /// Replaces the selection with an ordered set of exact local or projected references.
    /// </summary>
    /// <param name="references">
    /// The targets in selection order.
    /// </param>
    /// <param name="anchor">
    /// The range anchor, or null to use the first target.
    /// </param>
    /// <returns>
    /// False if any reference retired; the existing selection is unchanged in that case.
    /// </returns>
    bool TrySetSelection(
        IReadOnlyList<EditorObjectReference> references,
        EditorObjectReference? anchor
    );

    /// <summary>
    /// Resolves a stable type declaration in the active Editor catalog without resolving an object.
    /// </summary>
    /// <param name="typeID">
    /// The stable type ID captured by a query.
    /// </param>
    /// <returns>
    /// The active declaration, or null when it is unavailable to the Editor.
    /// </returns>
    Type? ResolveDeclaredType(Guid typeID);

    /// <summary>
    /// Opens a registered Inspector property field.
    /// </summary>
    /// <param name="targetType">
    /// The resolved declaration for registration lookup.
    /// </param>
    /// <param name="target">
    /// The selected target's neutral identity.
    /// </param>
    /// <param name="property">
    /// The exact serialized property name.
    /// </param>
    /// <param name="valueJson">
    /// The captured field value.
    /// </param>
    /// <param name="setValue">
    /// Submits edited JSON to the owning feature.
    /// </param>
    /// <param name="isCurrent">
    /// Checks whether the visible interval can still act on the target.
    /// </param>
    /// <returns>
    /// The active field, or null for the standard field.
    /// </returns>
    EditorPanelContent? OpenPropertyDrawer(
        Type targetType,
        EditorInspectorTarget target,
        string property,
        string valueJson,
        Action<string> setValue,
        Func<bool> isCurrent
    );

    /// <summary>
    /// Opens a registered Inspector body for the supplied active target.
    /// </summary>
    /// <param name="targetType">
    /// The resolved declaration for registration lookup.
    /// </param>
    /// <param name="target">
    /// The selected target's neutral identity.
    /// </param>
    /// <param name="isCurrent">
    /// Checks whether the visible interval can still act on the target.
    /// </param>
    /// <returns>
    /// The active body, or null for the standard Inspector.
    /// </returns>
    EditorPanelContent? OpenInspector(
        Type targetType,
        EditorInspectorTarget target,
        Func<bool> isCurrent
    );

    /// <summary>
    /// Opens a registered Inspector for a native asset, without opening a draft for installed sources.
    /// </summary>
    /// <param name="targetType">
    /// The imported asset type used to resolve the Inspector registration.
    /// </param>
    /// <param name="path">
    /// The current source path of the selected asset.
    /// </param>
    /// <param name="assetID">
    /// The persistent source asset identity.
    /// </param>
    /// <param name="isCurrent">
    /// Whether the presentation still owns this selection interval.
    /// </param>
    /// <returns>
    /// The host-owned content with its editable document identity, or an empty identity for
    /// a read-only asset. Returns null when the standard Inspector should be used.
    /// </returns>
    (EditorPanelContent content, Guid documentID)? OpenDocumentInspector(
        Type targetType,
        AssetPath path,
        Guid assetID,
        Func<bool> isCurrent
    );

    /// <summary>
    /// Advances a visible drawer on the Editor owner thread.
    /// </summary>
    /// <param name="content">
    /// The current presentation's drawer content.
    /// </param>
    /// <returns>
    /// True while the target and drawer remain active.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The content is null.
    /// </exception>
    bool AdvancePropertyDrawer(EditorPanelContent content);

    /// <summary>
    /// Releases an Inspector field's controls and queued activations on the Editor owner thread.
    /// </summary>
    /// <param name="content">
    /// The visible interval's content, including content already retired by a generation change.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The content is null.
    /// </exception>
    void ClosePropertyDrawer(EditorPanelContent content);

    /// <summary>
    /// Validates a transport address against this Editor's registered identity domains without creating a domain or rebinding a target.
    /// </summary>
    /// <param name="domain">
    /// The process-local domain number captured by this session's query.
    /// </param>
    /// <param name="runtimeID">
    /// The exact generation-safe runtime address.
    /// </param>
    /// <param name="persistentID">
    /// The captured persistent identity, checked against the resolved object.
    /// </param>
    /// <param name="reference">
    /// Receives a validated neutral reference, or default when unavailable.
    /// </param>
    /// <returns>
    /// True only for the same live object in this Editor's current domain set.
    /// </returns>
    /// <remarks>
    /// Call on the active Editor owner thread after validating the transport session. No target instance escapes this operation.
    /// </remarks>
    bool TryResolveObjectReference(
        int domain,
        int runtimeID,
        Guid persistentID,
        out EditorObjectReference reference
    );
}

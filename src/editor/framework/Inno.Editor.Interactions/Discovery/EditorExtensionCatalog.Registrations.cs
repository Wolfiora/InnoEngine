using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Collections;
using Inno.Editor.Core;
using Inno.Extensibility.Types;
using Inno.Scripting.Reload;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog
{
    internal sealed record Snapshot(
        WeakReference<TypeCacheSnapshot> typeSnapshot,
        ModuleRegistration[] localModules,
        ActionRegistration[] localActions,
        MenuSourceRegistration[] menuSources,
        DropRegistration[] drops,
        PanelRegistration[] hostPanels,
        ModalRegistration[] modals,
        HistoryHandlerRegistration[] historyHandlers,
        QueryRegistration[] localQueries,
        Dictionary<(Type target, string property), DrawerRegistration> drawers,
        Dictionary<Type, InspectorRegistration> inspectors,
        IReadOnlyDictionary<string, TextLanguageRegistration> textLanguages,
        (EditorSceneModeAttribute metadata, IEditorSceneMode mode)[] sceneModes,
        (EditorSceneToolAttribute metadata, IEditorSceneTool tool)[] sceneTools,
        StateRegistration[] hostState,
        object[] instances,
        IReadOnlyDictionary<object, object[]> constructionDependencies,
        IReadOnlyDictionary<Type, EditorShortcutArguments> shortcutArguments
    ) {
        internal Guid generation { get; set; } = Guid.NewGuid();

        internal ActionRegistration[] actions { get; set; } = localActions;
        internal QueryRegistration[] queries { get; set; } = localQueries;

        internal ModuleRegistration[] modules { get; set; } = localModules;
        internal StateRegistration[] state { get; set; } = hostState;
        internal PanelRegistration[] panels { get; set; } = hostPanels;

        internal IReadOnlyList<EditorPanelAttribute> panelDeclarations
            => Array.AsReadOnly(panels.Select(static registration => registration.attribute).ToArray());

        internal HashSet<EditorModule> quarantinedModules { get; } = new(ReferenceEqualityComparer.Instance);
        internal HashSet<EditorPanel> quarantinedPanels { get; } = new(ReferenceEqualityComparer.Instance);
        internal HashSet<EditorModal> quarantinedModals { get; } = new(ReferenceEqualityComparer.Instance);
        internal Dictionary<EditorPanelContent, (object extension, Func<bool> isCurrent)> openDrawers { get; } = [];
        internal HashSet<object> quarantinedInspectors { get; } = new(ReferenceEqualityComparer.Instance);
        internal HashSet<EditorModule> startedModules { get; } = new(ReferenceEqualityComparer.Instance);
        internal DependencyGraph<string> moduleGraph { get; set; } = CreateGraph(localModules);
        internal string? starting { get; set; }
        internal HashSet<EditorPanel> attachedPanels { get; } = new(ReferenceEqualityComparer.Instance);
    }

    internal sealed record ModuleRegistration(
        EditorModuleAttribute attribute,
        Type type,
        EditorModule module,
        bool isBuiltIn,
        string? pluginID,
        AuthoringModule? authoring = null
    );

    internal sealed record TextLanguageRegistration(
        EditorTextLanguageAttribute declaration,
        IEditorTextLanguageProvider provider
    );

    internal sealed record ActionRegistration(
        EditorActionAttribute attribute,
        Type type,
        EditorAction action,
        Type? targetType,
        Type? argumentType,
        EditorMenuAttribute[] menus,
        EditorToolbarItemAttribute[] toolbars,
        EditorShortcutAttribute[] shortcuts
    ) {
        internal string id { get; } = attribute.action;
        internal string? area { get; } = string.IsNullOrEmpty(attribute.area) ? null : attribute.area;
    }

    private readonly record struct ActionKey(
        string action,
        string area,
        Type? target,
        Type? argument,
        int priority
    );

    internal sealed record MenuSourceRegistration(
        string area,
        int priority,
        Type type,
        EditorMenuSource source
    );

    internal sealed record DropRegistration(
        Type sourceType,
        Type targetType,
        string area,
        int priority,
        Type type,
        EditorDrop drop
    );

    internal sealed record PanelRegistration(
        EditorPanelAttribute attribute,
        Type type,
        EditorPanel panel,
        string? iconID
    );

    internal sealed record ModalRegistration(
        EditorModalAttribute attribute,
        Type type,
        EditorModal modal
    );

    internal sealed record HistoryHandlerRegistration(
        EditorHistoryHandlerAttribute attribute,
        Type type,
        EditorHistoryHandler handler
    );

    internal sealed record StateRegistration(
        string id,
        StateOwnerKind kind,
        object owner,
        Action<EditorState>? capture,
        Action<EditorState>? restore
    );

    internal enum StateOwnerKind
    {
        Module,
        Panel
    }

    private readonly record struct PanelState(
        bool isOpen,
        ReadOnlyMemory<byte> payload
    );

    private readonly record struct ShortcutValidationEntry(
        ActionRegistration registration,
        string area,
        HotKeyGesture gesture
    );

    private sealed class ActivationState(
        Snapshot? previous,
        Snapshot candidate,
        HashSet<object> existing,
        EditorHistory.HandlerUpdate handlers
    ) {
        internal Snapshot? previous { get; } = previous;
        internal Snapshot candidate { get; } = candidate;
        internal HashSet<object> existing { get; } = existing;
        internal EditorHistory.HandlerUpdate handlers { get; } = handlers;
        internal List<ModuleRegistration> startedModules { get; } = [];
        internal List<PanelRegistration> attachedPanels { get; } = [];
        internal List<PanelRegistration> detachedPreviousPanels { get; } = [];
    }
}

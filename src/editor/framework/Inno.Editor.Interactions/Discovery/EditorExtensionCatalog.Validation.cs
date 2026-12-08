using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog
{
    private void ValidateShortcuts(ActionRegistration[] actions)
    {
        List<ShortcutValidationEntry> shortcuts = [];
        for (int actionIndex = 0; actionIndex < actions.Length; actionIndex++)
        {
            ActionRegistration registration = actions[actionIndex];
            for (int shortcutIndex = 0; shortcutIndex < registration.shortcuts.Length; shortcutIndex++)
            {
                EditorShortcutAttribute shortcut = registration.shortcuts[shortcutIndex];
                if (!string.IsNullOrEmpty(registration.attribute.area)
                    && !string.IsNullOrEmpty(shortcut.area)
                    && !string.Equals(registration.attribute.area, shortcut.area, StringComparison.Ordinal)
                ) {
                    throw new InvalidOperationException(
                        $"Editor shortcut on '{registration.id}' targets area '{shortcut.area}', " + $"outside its action area '{registration.attribute.area}'."
                    );
                }

                string effectiveArea = string.IsNullOrEmpty(shortcut.area) ? registration.attribute.area : shortcut.area;
                shortcuts.Add(new ShortcutValidationEntry(registration, effectiveArea, CreateShortcutGesture(shortcut)));
            }
        }

        for (int leftIndex = 0; leftIndex < shortcuts.Count; leftIndex++)
        {
            ShortcutValidationEntry left = shortcuts[leftIndex];
            for (int rightIndex = leftIndex + 1; rightIndex < shortcuts.Count; rightIndex++)
            {
                ShortcutValidationEntry right = shortcuts[rightIndex];
                bool sameAction = string.Equals(left.registration.id, right.registration.id, StringComparison.Ordinal);
                if (left.gesture != right.gesture
                    || left.registration.attribute.priority != right.registration.attribute.priority
                    || !string.Equals(left.area, right.area, StringComparison.Ordinal)
                    || !MayHaveEqualTargetSpecificity(left.registration.targetType, right.registration.targetType)
                ) {
                    continue;
                }

                if (sameAction)
                {
                    throw new InvalidOperationException(
                        $"Editor action '{left.registration.id}' declares duplicate shortcut " + $"'{left.gesture}' for area '{(string.IsNullOrEmpty(left.area) ? "*" : left.area)}'."
                    );
                }

                throw new InvalidOperationException(
                    $"Editor shortcut '{left.gesture}' is ambiguous between actions "
                    + $"'{left.registration.id}' and '{right.registration.id}' for area "
                    + $"'{(string.IsNullOrEmpty(left.area) ? "*" : left.area)}'."
                );
            }
        }
    }

    private HotKeyGesture CreateShortcutGesture(EditorShortcutAttribute shortcut)
        => shortcut.primary
           ? HotKeyGesture.Primary(shortcut.key, m_context.keyboard, shortcut.modifiers)
           : new HotKeyGesture(shortcut.key, shortcut.modifiers, m_context.keyboard.superModifierLabel);

    private static void ValidateActions(ActionRegistration[] actions)
    {
        foreach (IGrouping<ActionKey, ActionRegistration> group in actions.GroupBy(static value => new ActionKey(
            value.attribute.action,
            value.attribute.area,
            value.targetType,
            value.argumentType,
            value.attribute.priority
        ))) {
            if (group.Count() > 1)
            {
                throw new InvalidOperationException(
                    $"Editor action '{group.Key.action}' has conflicting registrations for area "
                    + $"'{(string.IsNullOrEmpty(group.Key.area) ? "*" : group.Key.area)}' and target "
                    + $"'{group.Key.target?.FullName ?? "*"}', argument '{group.Key.argument?.FullName ?? "none"}': "
                    + string.Join(
                        ", ",
                        group.Select(static value => $"{value.type.FullName} ({value.type.Assembly.GetName().Name})")
                    )
                );
            }
        }
    }

    private static bool MayHaveEqualTargetSpecificity(
        Type? left,
        Type? right
    ) {
        if (left == right)
        {
            return true;
        }
        if (left is null || right is null)
        {
            return false;
        }
        return left.IsInterface || right.IsInterface;
    }

    private static void ValidateToolbars(
        IReadOnlyList<ActionRegistration> actions,
        IReadOnlyList<EditorToolbarItemAttribute> toolbars
    ) {
        foreach (EditorToolbarItemAttribute toolbar in toolbars)
        {
            ActionRegistration[] matches = actions.Where(action => action.id == toolbar.action).ToArray();
            if (matches.Length > 0 && matches.All(static action => action.targetType is not null || action.argumentType is not null))
            {
                throw new InvalidOperationException(
                    $"Editor toolbar action '{toolbar.action}' must have a targetless overload without an argument."
                );
            }
        }
        for (int actionIndex = 0; actionIndex < actions.Count; actionIndex++)
        {
            ActionRegistration registration = actions[actionIndex];
            if (registration.toolbars.Length == 0)
            {
                continue;
            }
            for (int toolbarIndex = 0; toolbarIndex < registration.toolbars.Length; toolbarIndex++)
            {
                EditorToolbarItemAttribute toolbar = registration.toolbars[toolbarIndex];
                if (!string.IsNullOrEmpty(registration.attribute.area)
                    && !string.Equals(registration.attribute.area, toolbar.area, StringComparison.Ordinal)
                ) {
                    throw new InvalidOperationException(
                        $"Editor toolbar placement on '{registration.id}' targets area '{toolbar.area}', " + $"outside its action area '{registration.attribute.area}'."
                    );
                }
            }
        }

        IGrouping<(string id, string area), (string id, string area)>? duplicate = actions
            .SelectMany(static registration => registration.toolbars.Select(toolbar => (registration.id, toolbar.area)))
            .GroupBy(static placement => placement, EqualityComparer<(string id, string area)>.Default)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Editor action '{duplicate.Key.id}' has duplicate toolbar placements.");
        }
    }

    private static void ValidateDrops(DropRegistration[] drops)
    {
        foreach (IGrouping<(Type source, Type target, string area, int priority), DropRegistration> group in drops.GroupBy(
            static value => (value.sourceType, value.targetType, value.area, value.priority)
        )) {
            if (group.Count() > 1)
            {
                throw new InvalidOperationException("Editor drop registrations contain an ambiguous match.");
            }
        }
    }

    private static void ValidatePanels(PanelRegistration[] panels)
    {
        string? duplicate = panels
            .GroupBy(static value => value.attribute.id, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1)?.Key;
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Editor panel id '{duplicate}' is registered more than once.");
        }
    }

    private static void ValidateModals(ModalRegistration[] modals)
    {
        string? duplicate = modals
            .GroupBy(static value => value.attribute.id, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1)?.Key;
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Editor modal id '{duplicate}' is registered more than once.");
        }
    }

    private static void ValidateHistoryHandlers(HistoryHandlerRegistration[] handlers)
    {
        string? duplicate = handlers
            .GroupBy(static value => value.attribute.kind, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1)?.Key;
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Editor history handler kind '{duplicate}' is registered more than once.");
        }
    }

    private static IReadOnlyDictionary<string, EditorHistoryHandler> CreateHistoryHandlerMap(
        IReadOnlyList<HistoryHandlerRegistration> handlers
    ) {
        var result = new Dictionary<string, EditorHistoryHandler>(handlers.Count, StringComparer.Ordinal);
        for (int i = 0; i < handlers.Count; i++)
        {
            result.Add(handlers[i].attribute.kind, handlers[i].handler);
        }
        return result;
    }

    private static void ValidateExtensionIDs(
        IReadOnlyList<ModuleRegistration> modules,
        IReadOnlyList<PanelRegistration> panels
    ) {
        string? duplicate = modules
            .Select(static value => value.attribute.id)
            .Concat(panels.Select(static value => value.attribute.id))
            .GroupBy(static id => id, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1)?.Key;
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Editor extension id '{duplicate}' is registered more than once.");
        }
    }

    private static StateRegistration[] CreateStateRegistrations(
        IReadOnlyList<ModuleRegistration> modules,
        IReadOnlyList<PanelRegistration> panels
    ) {
        List<StateRegistration> result = [];
        for (int i = 0; i < modules.Count; i++)
        {
            ModuleRegistration module = modules[i];
            StateRegistration? registration = CreateStateRegistration(
                module.attribute.id,
                StateOwnerKind.Module,
                module.type,
                module.module,
                typeof(EditorModule)
            );
            if (registration is not null)
            {
                result.Add(registration);
            }
        }

        for (int i = 0; i < panels.Count; i++)
        {
            PanelRegistration panel = panels[i];
            StateRegistration? registration = CreateStateRegistration(
                panel.attribute.id,
                StateOwnerKind.Panel,
                panel.type,
                panel.panel,
                typeof(EditorPanel)
            );
            if (registration is not null)
            {
                result.Add(registration);
            }
        }

        return result.OrderBy(static value => value.id, StringComparer.Ordinal).ToArray();
    }

    private static StateRegistration? CreateStateRegistration(
        string id,
        StateOwnerKind kind,
        Type type,
        object owner,
        Type baseType
    ) {
        const BindingFlags C_FLAGS = BindingFlags.Instance | BindingFlags.NonPublic;
        MethodInfo capture = type.GetMethod(
            "Capture",
            C_FLAGS,
            binder: null,
            [typeof(EditorState)],
            modifiers: null
        ) ?? throw new InvalidOperationException($"Editor extension '{type.FullName}' has no state capture hook.");
        if (capture.DeclaringType == baseType)
        {
            return kind == StateOwnerKind.Module ? new StateRegistration(id, kind, owner, null, null) : null;
        }
        MethodInfo restore = type.GetMethod(
            "Restore",
            C_FLAGS,
            binder: null,
            [typeof(EditorState)],
            modifiers: null
        ) ?? throw new InvalidOperationException($"Editor extension '{type.FullName}' has no state restore hook.");
        return new StateRegistration(
            id,
            kind,
            owner,
            capture.CreateDelegate<Action<EditorState>>(owner),
            restore.CreateDelegate<Action<EditorState>>(owner)
        );
    }
}

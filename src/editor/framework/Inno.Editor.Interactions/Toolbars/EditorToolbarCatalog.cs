using System;
using System.Collections.Generic;

namespace Inno.Editor.Interactions;

internal sealed class EditorToolbarCatalog(
    EditorExtensionCatalog catalog,
    EditorActionRouter actions
) {
    internal EditorToolbarModel Build(EditorActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<(EditorToolbarItem item, string typeName)> items = [];
        EditorExtensionCatalog.Snapshot snapshot = catalog.extensions;
        for (int actionIndex = 0; actionIndex < snapshot.actions.Length; actionIndex++)
        {
            EditorExtensionCatalog.ActionRegistration registration = snapshot.actions[actionIndex];
            for (int toolbarIndex = 0; toolbarIndex < registration.toolbars.Length; toolbarIndex++)
            {
                EditorToolbarItemAttribute placement = registration.toolbars[toolbarIndex];
                if (!string.Equals(placement.area, context.area, StringComparison.Ordinal))
                {
                    continue;
                }

                EditorActionPresentation presentation = actions.Describe(registration.id, context);
                if (!presentation.isVisible)
                {
                    continue;
                }
                EditorToolbarIcon icon = presentation.isChecked && placement.activeIcon != EditorToolbarIcon.None
                                         ? placement.activeIcon
                                         : placement.icon;
                items.Add(
                    (new EditorToolbarItem(
                        registration.id,
                        icon,
                        presentation.displayName ?? placement.tooltip,
                        placement.order,
                        actions.Query(registration.id, context),
                        presentation
                    ), registration.type.FullName ?? registration.type.Name)
                );
            }
        }

        items.Sort(static (
            left,
            right
        ) =>
        {
            int order = left.item.order.CompareTo(right.item.order);
            if (order != 0)
            {
                return order;
            }
            int action = string.Compare(left.item.actionID, right.item.actionID, StringComparison.Ordinal);
            return action != 0
                   ? action
                   : string.Compare(left.typeName, right.typeName, StringComparison.Ordinal);
        });
        return new EditorToolbarModel(items.ConvertAll(static value => value.item), snapshot.generation);
    }
}

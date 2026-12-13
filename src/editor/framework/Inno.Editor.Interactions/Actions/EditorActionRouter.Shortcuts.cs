using System;
using System.Collections.Generic;
using Inno.Core.Events;
using Inno.Core.Input;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorActionRouter
{
    private List<ShortcutCandidate> CaptureShortcuts(
        string action,
        EditorActionContext context,
        KeyPressedEvent? keyEvent
    ) {
        List<ShortcutCandidate> result = [];
        if (!index.TryGetValue(action, out EditorExtensionCatalog.ActionRegistration[]? registrations))
        {
            return result;
        }
        var captured = new HashSet<EditorShortcutAttribute>();
        foreach (EditorExtensionCatalog.ActionRegistration registration in registrations)
        {
            if (registration.area is not null && registration.area != context.area
                || registration.targetType is not null && !registration.targetType.IsInstanceOfType(context.target)
            ) {
                continue;
            }
            bool hasExact = HasExactShortcut(registration, context.area);
            foreach (EditorShortcutAttribute shortcut in registration.shortcuts)
            {
                if (hasExact ? shortcut.area != context.area : shortcut.area.Length != 0)
                {
                    continue;
                }
                HotKeyGesture gesture = CreateGesture(shortcut);
                if (keyEvent is not null && !gesture.Matches(keyEvent) || !captured.Add(shortcut))
                {
                    continue;
                }
                try
                {
                    object? argument = shortcut.arguments is Type source
                                       ? catalog.extensions.shortcutArguments[source].Capture(new EditorShortcutContext(context))
                                       : null;
                    var supplied = new EditorActionContext(
                        editor,
                        interactions,
                        context.area,
                        context.target,
                        argument,
                        context.targets,
                        context.isPresentation,
                        context.cancellationToken
                    );
                    ResolvedAction? resolved = ResolveWithSpecificity(action, supplied);
                    if (resolved is not null && resolved.Value.conflict is null)
                    {
                        result.Add(new ShortcutCandidate(action, resolved.Value, gesture, supplied, result.Count));
                    }
                }
                catch (Exception failure)
                {
                    _ = Failure(
                        action,
                        context,
                        failure is OperationCanceledException ? EditorActionStatus.Canceled : EditorActionStatus.Failed,
                        failure.Message
                    );
                }
            }
        }
        return result;
    }

    private static int CompareShortcuts(
        ShortcutCandidate left,
        ShortcutCandidate right
    ) {
        int areaComparison = right.resolved.exactArea.CompareTo(left.resolved.exactArea);
        if (areaComparison != 0)
        {
            return areaComparison;
        }
        int distanceComparison = left.resolved.targetDistance.CompareTo(right.resolved.targetDistance);
        if (distanceComparison != 0)
        {
            return distanceComparison;
        }
        int priorityComparison = right.resolved.registration.attribute.priority.CompareTo(
            left.resolved.registration.attribute.priority
        );
        if (priorityComparison != 0)
        {
            return priorityComparison;
        }
        int actionComparison = string.Compare(left.action, right.action, StringComparison.Ordinal);
        return actionComparison != 0 ? actionComparison : left.order.CompareTo(right.order);
    }
}

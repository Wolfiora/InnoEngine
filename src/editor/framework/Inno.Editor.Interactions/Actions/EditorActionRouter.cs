using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorActionRouter(
    EditorExtensionCatalog catalog,
    EditorContext editor,
    EditorInteractions interactions,
    Logger log
) {
    private readonly Queue<PendingAction> m_pending = [];
    private readonly HashSet<string> m_presentationFailures = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_queryFailures = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_executionDiagnostics = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, EditorExtensionCatalog.ActionRegistration[]>? m_byID;
    private Dictionary<(KeyCode key, KeyModifier modifiers, string area), string[]>? m_shortcutIndex;

    internal EditorActionState Query(
        string action,
        EditorActionContext context
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(context);
        interactions.EnsureOwnerThread();
        using EditorInteractions.ActionInvocation invocation = interactions.EnterActionScope();
        ResolvedAction? resolved = ResolveWithSpecificity(action, context);
        if (resolved?.conflict is string conflict)
        {
            return new EditorActionState(true, false, unavailableReason: conflict);
        }
        EditorExtensionCatalog.ActionRegistration? registration = resolved?.registration;
        if (registration is null)
        {
            return EditorActionState.hidden;
        }
        try
        {
            EditorActionState state = registration.action.QueryInternal(context);
            m_queryFailures.Remove(action);
            return state;
        }
        catch (Exception exception)
        {
            if (m_queryFailures.Add(action))
            {
                log.Write(LogLevel.Error, "Editor action '{0}' query failed: {1}", [action, exception]);
            }
            return EditorActionState.disabled;
        }
    }

    internal EditorActionResult Execute(
        string action,
        EditorActionContext context
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(context);
        interactions.EnsureOwnerThread();
        using EditorInteractions.ActionInvocation invocation = interactions.EnterActionScope();
        foreach (IdentityObject identityTarget in context.targets.OfType<IdentityObject>())
        {
            if (identityTarget.identity.runtimeIdentity is not RuntimeIdentity identity
                || !interactions.TryResolveIdentity(identity, out IdentityObject? live)
                || !ReferenceEquals(live, identityTarget)
            ) {
                return Failure(action, context, EditorActionStatus.TargetUnavailable, "A target no longer belongs to this Editor session.");
            }
        }
        ResolvedAction? resolved = ResolveWithSpecificity(action, context);
        if (resolved?.conflict is string conflict)
        {
            return Failure(action, context, EditorActionStatus.Conflict, conflict);
        }
        EditorExtensionCatalog.ActionRegistration? registration = resolved?.registration;
        if (registration is null)
        {
            return index.ContainsKey(action)
                   ? Failure(
                       action,
                       context,
                       EditorActionStatus.InvalidArguments,
                       $"Action '{action}' does not accept this target, area or argument."
                   )
                   : Failure(action, context, EditorActionStatus.NotFound, $"Action '{action}' is not declared by the current generation.");
        }
        try
        {
            EditorActionState state = registration.action.QueryInternal(context);
            if (!state.isEnabled)
            {
                return Failure(
                    action,
                    context,
                    EditorActionStatus.Unavailable,
                    state.unavailableReason ?? $"Action '{action}' is currently unavailable."
                );
            }
            interactions.PrepareOperation();
            EditorActionResult result = registration.action.ExecuteInternal(context);
            if (!result.accepted)
            {
                return Failure(action, context, result.status, result.message, result.diagnostic);
            }
            string group = action;
            if (m_executionDiagnostics.Remove(group))
            {
                interactions.ClearActionDiagnostic(group);
            }
            if (result.succeeded)
            {
                NotifyCompleted(action, context, result);
            }
            return result;
        }
        catch (OperationCanceledException exception)
        {
            TryCancel(registration.action, action, "cancellation cleanup");
            return Failure(action, context, EditorActionStatus.Canceled, exception.Message);
        }
        catch (Exception exception)
        {
            TryCancel(registration.action, action, "execution cleanup");
            log.Write(LogLevel.Error, "Editor action '{0}' failed: {1}", [action, exception]);
            return Failure(action, context, EditorActionStatus.Failed, exception.Message);
        }
    }

    internal bool Present(
        string action,
        EditorActionContext context
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(context);
        EditorExtensionCatalog.ActionRegistration? registration = Resolve(action, context, ignoreArgument: true);
        if (registration is null)
        {
            return false;
        }
        try
        {
            bool presented = registration.action.PresentInternal(context);
            m_presentationFailures.Remove(action);
            return presented;
        }
        catch (Exception exception)
        {
            TryCancel(registration.action, action, "presentation cleanup");
            if (m_presentationFailures.Add(action))
            {
                log.Write(LogLevel.Error, "Editor action '{0}' presentation failed: {1}", [action, exception]);
            }
            return false;
        }
    }

    internal bool IsActive(
        string action,
        EditorActionContext context
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(context);
        EditorExtensionCatalog.ActionRegistration? registration = Resolve(action, context);
        return registration is not null && registration.action.IsActiveFor(context.target);
    }

    internal void Enqueue(
        string action,
        EditorActionContext context
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(context);
        m_pending.Enqueue(
            new PendingAction(
                action,
                context.area,
                EditorTargetReference.Capture(context.target),
                context.target is not null,
                EditorTargetReference.Capture(context.argument),
                context.argument is not null,
                context.targets.Select(EditorTargetReference.Capture).ToArray(),
                context.isPresentation
            )
        );
    }

    internal void Flush()
    {
        while (m_pending.TryDequeue(out PendingAction? request))
        {
            object? target = request.target.Resolve(interactions);
            object? argument = request.argument.Resolve(interactions);
            object?[] resolvedTargets = request.targets.Select(reference => reference.Resolve(interactions)).ToArray();
            if (request.hasTarget && target is null
                || request.hasArgument && argument is null
                || resolvedTargets.Any(static value => value is null)
            ) {
                _ = Failure(
                    request.action,
                    new EditorActionContext(editor, interactions, request.area, target),
                    EditorActionStatus.TargetUnavailable,
                    "A queued target or argument is no longer available."
                );
                continue;
            }
            _ = Execute(
                request.action,
                new EditorActionContext(
                    editor,
                    interactions,
                    request.area,
                    target,
                    argument,
                    Array.AsReadOnly(resolvedTargets.Select(static value => value!).ToArray()),
                    isPresentation: request.isPresentation
                )
            );
        }
    }

    internal void Clear(IReadOnlyList<EditorExtensionCatalog.ActionRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        m_pending.Clear();
        m_presentationFailures.Clear();
        m_queryFailures.Clear();
        foreach (string group in m_executionDiagnostics)
        {
            interactions.ClearActionDiagnostic(group);
        }
        m_executionDiagnostics.Clear();
        InvalidateDiscovery();
        for (int i = 0; i < registrations.Count; i++)
        {
            EditorExtensionCatalog.ActionRegistration registration = registrations[i];
            TryCancel(registration.action, registration.id, "runtime shutdown");
        }
    }

    internal void ResetTransientState()
    {
        m_pending.Clear();
        m_presentationFailures.Clear();
        m_queryFailures.Clear();
        InvalidateDiscovery();
    }

    internal void InvalidateDiscovery()
    {
        m_byID = null;
        m_shortcutIndex = null;
        m_descriptors = null;
    }

    internal void LosePresentationExcept(object? target)
    {
        var visited = new HashSet<EditorAction>(ReferenceEqualityComparer.Instance);
        foreach (EditorExtensionCatalog.ActionRegistration registration in catalog.extensions.actions)
        {
            EditorAction action = registration.action;
            if (!visited.Add(action) || !action.isActive || action.IsActiveFor(target))
            {
                continue;
            }
            try
            {
                action.LosePresentationInternal();
            }
            catch (Exception exception)
            {
                log.Write(
                    LogLevel.Error,
                    "Editor action '{0}' failed while losing presentation focus: {1}",
                    [registration.attribute.action, exception]
                );
            }
        }
    }

    internal bool TryGetShortcut(
        string action,
        string area,
        object? target,
        out HotKeyGesture gesture
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(area);
        var context = new EditorActionContext(editor, interactions, area, target);
        EditorExtensionCatalog.ActionRegistration? registration = Resolve(action, context);
        return TryResolveShortcut(registration, area, out gesture);
    }

    internal bool DispatchShortcut(
        KeyPressedEvent keyEvent,
        string area,
        object? target,
        IReadOnlyList<object> targets
    ) {
        if (keyEvent.repeat)
        {
            return false;
        }
        m_shortcutIndex ??= BuildShortcutIndex();
        KeyModifier modifiers = new HotKeyGesture(keyEvent.key, keyEvent.modifiers).normalizedModifiers;
        _ = m_shortcutIndex.TryGetValue((keyEvent.key, modifiers, area), out string[]? exact);
        _ = m_shortcutIndex.TryGetValue((keyEvent.key, modifiers, string.Empty), out string[]? global);
        if (exact is null && global is null)
        {
            return false;
        }
        var context = new EditorActionContext(editor, interactions, area, target, targets: targets, isPresentation: true);
        List<ShortcutCandidate> candidates = [];
        for (int pass = 0; pass < 2; pass++)
        {
            string[]? actionIDs = pass == 0 ? exact : global;
            if (actionIDs is null)
            {
                continue;
            }
            foreach (string action in actionIDs)
            {
                if (pass == 1 && exact is not null && Array.IndexOf(exact, action) >= 0)
                {
                    continue;
                }
                ResolvedAction? resolved = ResolveWithSpecificity(action, context);
                if (resolved is null || resolved.Value.conflict is not null)
                {
                    continue;
                }
                EditorExtensionCatalog.ActionRegistration registration = resolved.Value.registration;
                bool hasExact = HasExactShortcut(registration, area);
                foreach (EditorShortcutAttribute shortcut in registration.shortcuts)
                {
                    if (hasExact ? !string.Equals(shortcut.area, area, StringComparison.Ordinal) : !string.IsNullOrEmpty(shortcut.area))
                    {
                        continue;
                    }
                    HotKeyGesture gesture = CreateGesture(shortcut);
                    if (!gesture.Matches(keyEvent))
                    {
                        continue;
                    }
                    candidates.Add(new ShortcutCandidate(action, resolved.Value, gesture));
                    break;
                }
            }
        }

        candidates.Sort(static (
            left,
            right
        ) =>
        {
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
            return string.Compare(left.action, right.action, StringComparison.Ordinal);
        });
        for (int i = 0; i < candidates.Count; i++)
        {
            ShortcutCandidate candidate = candidates[i];
            if (Execute(candidate.action, context).accepted)
            {
                return true;
            }
        }

        return false;
    }

    internal IReadOnlyList<EditorMenuItem> BuildUnplacedCommands(
        EditorActionContext context,
        IReadOnlySet<string> placed
    ) {
        List<EditorMenuItem> result = [];
        foreach (string id in index.Keys)
        {
            if (placed.Contains(id))
            {
                continue;
            }
            EditorActionState state = Query(id, context);
            if (!state.isVisible)
            {
                continue;
            }
            string label = state.displayName ?? id;
            result.Add(new EditorMenuItem(label, id, 0, false, state));
        }

        result.Sort(static (
            left,
            right
        ) => StringComparer.OrdinalIgnoreCase.Compare(left.label, right.label));
        return result;
    }

    private IReadOnlyDictionary<string, EditorExtensionCatalog.ActionRegistration[]> index
        => m_byID ??= catalog.extensions.actions.GroupBy(
            static registration => registration.id,
            StringComparer.Ordinal
        ).ToDictionary(static group => group.Key, static group => group.ToArray(), StringComparer.Ordinal);

    private bool TryResolveShortcut(
        EditorExtensionCatalog.ActionRegistration? registration,
        string area,
        out HotKeyGesture gesture
    ) {
        if (registration is not null)
        {
            bool hasExact = HasExactShortcut(registration, area);
            foreach (EditorShortcutAttribute shortcut in registration.shortcuts)
            {
                if (hasExact ? !string.Equals(shortcut.area, area, StringComparison.Ordinal) : !string.IsNullOrEmpty(shortcut.area))
                {
                    continue;
                }
                gesture = CreateGesture(shortcut);
                return true;
            }
        }
        gesture = default;
        return false;
    }

    private EditorExtensionCatalog.ActionRegistration? Resolve(
        string action,
        EditorActionContext context,
        bool ignoreArgument = false
    ) {
        ResolvedAction? resolved = ResolveWithSpecificity(action, context, ignoreArgument: ignoreArgument);
        return resolved?.conflict is null ? resolved?.registration : null;
    }

    private ResolvedAction? ResolveWithSpecificity(
        string action,
        EditorActionContext context,
        string? argumentContract = null,
        bool ignoreArgument = false
    ) {
        EditorExtensionCatalog.ActionRegistration? best = null;
        int bestDistance = int.MaxValue;
        string? conflict = null;
        if (!index.TryGetValue(action, out EditorExtensionCatalog.ActionRegistration[]? registrations))
        {
            return null;
        }
        foreach (EditorExtensionCatalog.ActionRegistration registration in registrations)
        {
            bool exactArea = registration.area is not null;
            if (exactArea && !string.Equals(registration.area, context.area, StringComparison.Ordinal))
            {
                continue;
            }

            int distance = int.MaxValue;
            Type? targetType = registration.targetType;
            if (targetType is not null)
            {
                if (context.target is null || !EditorTypeDistance.TryGet(context.target.GetType(), targetType, out distance))
                {
                    continue;
                }
            }

            Type? argumentType = registration.argumentType;
            bool acceptsArgument = argumentType is null
                                   ? context.argument is null
                                   : context.argument is not null && argumentType.IsInstanceOfType(context.argument);
            if (argumentContract is not null
                ? !string.Equals(ContractName(argumentType), argumentContract, StringComparison.Ordinal)
                : !ignoreArgument && !acceptsArgument
            ) {
                continue;
            }

            bool bestExactArea = best?.area is not null;
            if (best is null
                || exactArea
                   && !bestExactArea
                || exactArea == bestExactArea
                   && (distance < bestDistance
                       || distance == bestDistance
                          && registration.attribute.priority > best.attribute.priority)
            ) {
                best = registration;
                bestDistance = distance;
                conflict = null;
            }
            else if (exactArea == bestExactArea && distance == bestDistance
                     && registration.attribute.priority == best.attribute.priority
            ) {
                conflict ??= $"Action '{action}' has equally applicable contributions: "
                             + $"'{best.type.FullName}' ({best.type.Assembly.GetName().Name})";
                conflict += $", '{registration.type.FullName}' ({registration.type.Assembly.GetName().Name})";
            }
        }

        return best is null ? null : new ResolvedAction(best, bestDistance, best.area is not null, conflict);
    }

    private HotKeyGesture CreateGesture(EditorShortcutAttribute shortcut)
        => shortcut.primary
           ? HotKeyGesture.Primary(shortcut.key, editor.keyboard, shortcut.modifiers)
           : new HotKeyGesture(shortcut.key, shortcut.modifiers, editor.keyboard.superModifierLabel);

    private Dictionary<(KeyCode key, KeyModifier modifiers, string area), string[]> BuildShortcutIndex()
    {
        var candidates = new Dictionary<(KeyCode key, KeyModifier modifiers, string area), HashSet<string>>();
        foreach (EditorExtensionCatalog.ActionRegistration registration in catalog.extensions.actions)
        {
            foreach (EditorShortcutAttribute shortcut in registration.shortcuts)
            {
                HotKeyGesture gesture = CreateGesture(shortcut);
                string area = string.IsNullOrEmpty(shortcut.area) ? registration.area ?? string.Empty : shortcut.area;
                (KeyCode key, KeyModifier normalizedModifiers, string area) key = (gesture.key, gesture.normalizedModifiers, area);
                if (!candidates.TryGetValue(key, out HashSet<string>? actions))
                {
                    candidates.Add(key, actions = new(StringComparer.Ordinal));
                }
                actions.Add(registration.id);
            }
        }
        return candidates.ToDictionary(
            static pair => pair.Key,
            static pair => pair.Value.OrderBy(static value => value, StringComparer.Ordinal).ToArray()
        );
    }

    private void TryCancel(
        EditorAction action,
        string actionID,
        string phase
    ) {
        try
        {
            action.CancelInternal();
        }
        catch (Exception exception)
        {
            log.Write(LogLevel.Error, "Editor action '{0}' failed during {1}: {2}", [actionID, phase, exception]);
        }
    }

    private void NotifyCompleted(
        string action,
        EditorActionContext context,
        EditorActionResult result
    ) {
        string group = action + "/observers";
        try
        {
            interactions.events.Emit(new EditorActionCompletedEvent(action, context.area, result, context.isPresentation));
            if (m_executionDiagnostics.Remove(group))
            {
                interactions.ClearActionDiagnostic(group);
            }
        }
        catch (Exception exception)
        {
            log.Write(LogLevel.Error, "Editor action '{0}' completion observer failed: {1}", [action, exception]);
            var diagnostic = new Diagnostic(
                "EDITOR-ACTION-OBSERVER",
                exception.Message,
                DiagnosticSeverity.Error,
                semanticID: action
            );
            interactions.PublishActionDiagnostic(group, diagnostic);
            m_executionDiagnostics.Add(group);
        }
    }

    private EditorActionResult Failure(
        string action,
        EditorActionContext context,
        EditorActionStatus status,
        string message,
        Diagnostic? diagnostic = null
    ) {
        if (string.IsNullOrWhiteSpace(message))
        {
            message = $"Action '{action}' ended with status {status}.";
        }
        Guid? objectID = (context.target as IdentityObject)?.identity.persistentID;
        diagnostic ??= new Diagnostic(
            $"EDITOR-ACTION-{status}",
            message,
            status == EditorActionStatus.Failed ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
            semanticID: action,
            objectID: objectID == Guid.Empty ? null : objectID
        );
        if (index.ContainsKey(action))
        {
            string group = action;
            interactions.PublishActionDiagnostic(group, diagnostic);
            m_executionDiagnostics.Add(group);
        }
        return EditorActionResult.Failure(status, message, diagnostic);
    }

    private static bool HasExactShortcut(
        EditorExtensionCatalog.ActionRegistration registration,
        string area
    ) {
        foreach (EditorShortcutAttribute shortcut in registration.shortcuts)
        {
            if (!string.IsNullOrEmpty(shortcut.area) && string.Equals(shortcut.area, area, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private sealed record PendingAction(
        string action,
        string area,
        EditorTargetReference target,
        bool hasTarget,
        EditorTargetReference argument,
        bool hasArgument,
        EditorTargetReference[] targets,
        bool isPresentation
    );

    private readonly record struct ResolvedAction(
        EditorExtensionCatalog.ActionRegistration registration,
        int targetDistance,
        bool exactArea,
        string? conflict
    );

    private readonly record struct ShortcutCandidate(
        string action,
        ResolvedAction resolved,
        HotKeyGesture gesture
    );
}

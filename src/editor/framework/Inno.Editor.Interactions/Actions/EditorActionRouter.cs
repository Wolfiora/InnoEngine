using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
    private readonly EditorTypeDistance m_editorTypeDistance = new();
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly EditorXmlDocumentation m_editorXmlDocumentation = new();
    private readonly Queue<PendingAction> m_pending = [];
    private readonly List<PendingCompletion> m_pendingCompletions = [];
    private readonly HashSet<string> m_queryFailures = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_executionDiagnostics = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, EditorExtensionCatalog.ActionRegistration[]>? m_byID;
    private Dictionary<(KeyCode key, KeyModifier modifiers, string area), string[]>? m_shortcutIndex;

    internal EditorActionAvailability Query(
        string action,
        EditorActionContext context
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(context);
        interactions.EnsureOwnerThread();
        using EditorInteractions.ActionInvocation invocation = interactions.EnterActionScope();
        return CheckAvailability(action, context);
    }

    internal EditorActionPresentation Describe(
        string action,
        EditorActionContext context
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(context);
        interactions.EnsureOwnerThread();
        using EditorInteractions.ActionInvocation invocation = interactions.EnterActionScope();
        ResolvedAction? resolved = ResolveWithSpecificity(action, context);
        if (resolved is null)
        {
            return EditorActionPresentation.hidden;
        }
        if (resolved.Value.conflict is not null)
        {
            return EditorActionPresentation.visible;
        }
        try
        {
            return resolved.Value.registration.action.DescribeInternal(context);
        }
        catch (Exception exception)
        {
            ReportQueryFailure(action, exception);
            return EditorActionPresentation.visible;
        }
    }

    internal EditorActionResult Execute(
        string action,
        EditorActionContext context
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(context);
        interactions.EnsureOwnerThread();
        if (context.isPresentation)
        {
            try
            {
                interactions.PreparePresentationAction();
            }
            catch (OperationCanceledException failure)
            {
                return Failure(action, context, EditorActionStatus.Canceled, failure.Message);
            }
            catch (Exception failure)
            {
                return Failure(action, context, EditorActionStatus.Failed, failure.Message);
            }
        }
        using EditorInteractions.ActionInvocation invocation = interactions.EnterActionScope();
        if (!TargetsAreLive(context))
        {
            return Failure(action, context, EditorActionStatus.TargetUnavailable, "A target no longer belongs to this Editor session.");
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
            if (interactions.CheckClientEditAdmission(registration.attribute) is EditorActionResult rejected)
            {
                return Failure(action, context, rejected.status, rejected.message);
            }
            EditorActionAvailability availability = registration.action.QueryInternal(context);
            if (!availability.canExecute)
            {
                return Failure(action, context, availability.status, availability.reason);
            }
            interactions.PrepareOperation();
            if (interactions.CheckClientEditAdmission(registration.attribute) is EditorActionResult changed)
            {
                return Failure(action, context, changed.status, changed.message);
            }
            if (!TargetsAreLive(context))
            {
                return Failure(
                    action,
                    context,
                    EditorActionStatus.TargetUnavailable,
                    "A target retired while pending edits were completed."
                );
            }
            availability = registration.action.QueryInternal(context);
            if (!availability.canExecute)
            {
                return Failure(action, context, availability.status, availability.reason);
            }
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
                NotifyCompleted(action, context.area, context.isPresentation, result);
            }
            else if (result.status == EditorActionStatus.Running && result.completion is Task<EditorActionResult> completion)
            {
                m_pendingCompletions.Add(new PendingCompletion(action, context.area, context.isPresentation, completion));
                return EditorActionResult.Pending(completion);
            }
            return result;
        }
        catch (OperationCanceledException exception)
        {
            return Failure(action, context, EditorActionStatus.Canceled, exception.Message);
        }
        catch (Exception exception)
        {
            log.Write(LogLevel.Error, "Editor action '{0}' failed: {1}", [action, exception]);
            return Failure(action, context, EditorActionStatus.Failed, exception.Message);
        }
    }

    internal void Clear()
    {
        m_pending.Clear();
        ClearPendingCompletions();
        m_queryFailures.Clear();
        foreach (string group in m_executionDiagnostics)
        {
            interactions.ClearActionDiagnostic(group);
        }
        m_executionDiagnostics.Clear();
        InvalidateDiscovery();
    }

    internal void ResetTransientState()
    {
        m_pending.Clear();
        ClearPendingCompletions();
        m_queryFailures.Clear();
        InvalidateDiscovery();
    }

    internal void InvalidateDiscovery()
    {
        m_byID = null;
        m_shortcutIndex = null;
        m_descriptors = null;
    }

    internal bool TryGetShortcut(
        string action,
        string area,
        object? target,
        out HotKeyGesture gesture
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(area);
        interactions.EnsureOwnerThread();
        using EditorInteractions.ActionInvocation invocation = interactions.EnterActionScope();
        var context = new EditorActionContext(editor, interactions, area, target);
        List<ShortcutCandidate> candidates = CaptureShortcuts(action, context, null);
        candidates.Sort(CompareShortcuts);
        gesture = candidates.Count == 0 ? default : candidates[0].gesture;
        return candidates.Count != 0;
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
        interactions.EnsureOwnerThread();
        try
        {
            interactions.PreparePresentationAction();
        }
        catch (Exception failure)
        {
            _ = Failure(
                (exact ?? global!)[0],
                context,
                failure is OperationCanceledException ? EditorActionStatus.Canceled : EditorActionStatus.Failed,
                failure.Message
            );
            return false;
        }
        using EditorInteractions.ActionInvocation invocation = interactions.EnterActionScope();
        List<ShortcutCandidate> candidates = [];
        foreach (string action in (exact ?? []).Concat(global ?? []).Distinct(StringComparer.Ordinal))
        {
            candidates.AddRange(CaptureShortcuts(action, context, keyEvent));
        }
        candidates.Sort(CompareShortcuts);
        for (int i = 0; i < candidates.Count; i++)
        {
            ShortcutCandidate candidate = candidates[i];
            if (Execute(candidate.action, candidate.context).accepted)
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
            EditorActionPresentation presentation = Describe(id, context);
            if (!presentation.isVisible)
            {
                continue;
            }
            string label = presentation.displayName ?? id;
            result.Add(new EditorMenuItem(label, id, 0, false, Query(id, context), presentation));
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

    private void ReportQueryFailure(
        string action,
        Exception exception
    ) {
        if (m_queryFailures.Add(action))
        {
            log.Write(LogLevel.Error, "Editor action '{0}' query failed: {1}", [action, exception]);
        }
    }

    private ResolvedAction? ResolveWithSpecificity(
        string action,
        EditorActionContext context,
        string? argumentContract = null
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
                if (context.target is null || !m_editorTypeDistance.TryGet(context.target.GetType(), targetType, out distance))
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
                : !acceptsArgument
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

    private bool TargetsAreLive(EditorActionContext context)
    {
        foreach (IdentityObject target in context.targets.OfType<IdentityObject>())
        {
            if (target.identity.runtimeIdentity is not RuntimeIdentity identity
                || !interactions.TryResolveIdentity(identity, out IdentityObject? live)
                || !ReferenceEquals(live, target)
            ) {
                return false;
            }
        }
        return true;
    }

    private void NotifyCompleted(
        string action,
        string area,
        bool isPresentation,
        EditorActionResult result
    ) {
        string group = action + "/observers";
        try
        {
            interactions.events.Emit(new EditorActionCompletedEvent(action, area, result, isPresentation));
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

    private void FlushPendingCompletions()
    {
        int remaining = m_pendingCompletions.Count;
        int index = 0;
        while (remaining > 0 && index < m_pendingCompletions.Count)
        {
            remaining--;
            PendingCompletion pending = m_pendingCompletions[index];
            if (!pending.completion.IsCompleted)
            {
                index++;
                continue;
            }
            m_pendingCompletions.RemoveAt(index);
            if (pending.completion.IsFaulted)
            {
                _ = pending.completion.Exception;
                continue;
            }
            if (pending.completion.IsCompletedSuccessfully)
            {
                EditorActionResult result = pending.completion.Result;
                if (result.succeeded)
                {
                    NotifyCompleted(pending.action, pending.area, pending.isPresentation, result);
                }
            }
        }
    }

    private void ClearPendingCompletions()
    {
        foreach (PendingCompletion pending in m_pendingCompletions)
        {
            if (pending.completion.IsFaulted)
            {
                _ = pending.completion.Exception;
            }
            else if (!pending.completion.IsCompleted)
            {
                _ = pending.completion.ContinueWith(
                    static completed => _ = completed.Exception,
                    default,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default
                );
            }
        }
        m_pendingCompletions.Clear();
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

    private readonly record struct ResolvedAction(
        EditorExtensionCatalog.ActionRegistration registration,
        int targetDistance,
        bool exactArea,
        string? conflict
    );

    private sealed record PendingCompletion(
        string action,
        string area,
        bool isPresentation,
        Task<EditorActionResult> completion
    );

    private readonly record struct ShortcutCandidate(
        string action,
        ResolvedAction resolved,
        HotKeyGesture gesture,
        EditorActionContext context,
        int order
    );
}

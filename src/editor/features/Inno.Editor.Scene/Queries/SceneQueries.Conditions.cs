using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Annotations;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    private const int MAX_CONDITION_READS = 64;
    private readonly ConditionalWeakTable<EngineObject, ConditionResult> m_conditions = new();
    private readonly Dictionary<EditorObjectReference, ConditionRead> m_pendingConditions = [];

    internal ulong conditionVersion { get; private set; }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        if (m_pendingConditions.Count == 0) return;
        foreach ((EditorObjectReference reference, ConditionRead read) in m_pendingConditions.ToArray())
        {
            bool current = ReferenceEquals(authoring, read.session) && read.session.revision == read.generation;
            if (current && !read.request.IsCompleted) continue;

            m_pendingConditions.Remove(reference);
            conditionVersion++;
            if (!current || FindLocalTarget<EngineObject>(reference) is not { } target
                || target is not (MissingGameBehavior or MissingGameSystem)
            ) {
                _ = read.CancelAsync();
                continue;
            }
            string? error = read.request.Exception?.GetBaseException().Message;
            if (CaptureState(target).AsSpan().SequenceEqual(read.state))
            {
                IReadOnlyDictionary<string, bool>? fields = read.request.IsCompletedSuccessfully ? read.request.Result.visibility : null;
                m_conditions.AddOrUpdate(target, new ConditionResult(read.typeID, read.generation, read.digest, fields, error));
            }
            read.published.TrySetResult();
            // A gesture can change several fields before the worker replies. Only publish a page for the current state.
            foreach (ConditionPage page in read.pages)
            {
                if (page.cancellationToken.IsCancellationRequested)
                {
                    page.source.TrySetCanceled(page.cancellationToken);
                    continue;
                }
                try
                {
                    IReadOnlyList<ScenePropertySnapshot> rows = GetProperties(reference, page.offset, page.count);
                    if (m_pendingConditions.TryGetValue(reference, out ConditionRead? next))
                    {
                        next.pages.Add(page);
                    }
                    else
                    {
                        page.source.TrySetResult(rows);
                    }
                }
                catch (Exception failure)
                {
                    page.source.TrySetException(failure);
                }
            }
        }
    }

    internal Task? PendingConditions(EditorObjectReference reference)
        => m_pendingConditions.GetValueOrDefault(reference)?.published.Task;

    internal void RefreshGestureConditions(
        EngineObject target,
        IReadOnlyList<ScenePropertyAssignment> assignments
    ) {
        if (!m_conditions.TryGetValue(target, out ConditionResult? result) || result.visibility is null) return;
        foreach (ScenePropertyAssignment assignment in assignments)
        {
            if (result.visibility.ContainsKey(assignment.property))
            {
                // The next sample must see the predicate evaluated against this sample's accepted value.
                ResolveComputedVisibility(target, result.typeID, assignment.property, CaptureState(target), out _);
                return;
            }
        }
    }

    private void RetireConditions()
    {
        foreach (ConditionRead pending in m_pendingConditions.Values)
        {
            _ = pending.CancelAsync();
        }
        m_pendingConditions.Clear();
        m_conditions.Clear();
    }

    private InspectionPropertyState DescribeDetached(
        EngineObject target,
        AuthoringType declaration,
        string name,
        IReadOnlyDictionary<string, object?>? values,
        byte[]? state,
        out string reason
    ) {
        AuthoringField field = declaration.fields[name];
        bool visible = field.visible;
        reason = string.Empty;
        foreach (AuthoringCondition condition in field.conditions)
        {
            if (!visible) break;
            state ??= CaptureState(target);
            values ??= ReadDetachedValues(target, declaration, state);
            if (!values.ContainsKey(condition.member))
            {
                visible = ResolveComputedVisibility(target, declaration.id, name, state, out reason);
                break;
            }
            bool matches = m_inspectionMetadata.MatchesCondition(
                values,
                condition.member,
                Enum.Parse<InspectorCondition>(condition.comparison),
                condition.expected
            );
            visible = matches != condition.hide;
        }
        bool readOnly = field.readOnly || !m_workspace.CanEdit(OwnerScene(target));
        if (!visible && reason.Length == 0)
        {
            reason = $"Property '{name}' is hidden by the current Inspector conditions.";
        }
        if (readOnly && reason.Length == 0) reason = $"Property '{name}' is read-only.";
        return new InspectionPropertyState(
            name,
            field.label,
            field.tooltip,
            visible,
            readOnly,
            field.minimum,
            field.maximum,
            field.conditions.Select(static condition => condition.member).ToArray()
        );
    }

    private bool ResolveComputedVisibility(
        EngineObject target,
        Guid typeID,
        string name,
        byte[] state,
        out string reason
    ) {
        reason = string.Empty;
        if (authoring is not { revision: { } generation } session)
        {
            reason = "The authoring generation has retired.";
            return false;
        }
        if (m_conditions.TryGetValue(target, out ConditionResult? result) && result.generation == generation
            && result.digest.AsSpan().SequenceEqual(SHA256.HashData(state))
        ) {
            if (result.visibility is not null && result.visibility.TryGetValue(name, out bool visible)) return visible;
            reason = result.error ?? $"The condition on '{name}' could not be evaluated on the detached owner.";
            return false;
        }

        EditorObjectReference reference = EditorObjectReference.Capture(target);
        if (!m_pendingConditions.ContainsKey(reference))
        {
            if (m_pendingConditions.Count >= MAX_CONDITION_READS)
            {
                reason = "The authoring inspection queue is full.";
                return false;
            }
            var element = new AuthoringElement(typeID, state, new Dictionary<string, string>());
            Task<AuthoringElement> request = session.PrepareElementAsync(generation, element, []);
            m_pendingConditions.Add(reference, new ConditionRead(session, typeID, generation, state, request));
        }
        reason = "Waiting for the script to evaluate its Inspector conditions.";
        return false;
    }

    private static byte[] CaptureState(EngineObject target)
        => target is MissingGameBehavior component
           ? component.CaptureSerializedState()
           : ((MissingGameSystem)target).CaptureSerializedState();

    private sealed record ConditionResult(
        Guid typeID,
        long generation,
        byte[] digest,
        IReadOnlyDictionary<string, bool>? visibility,
        string? error
    );

    private sealed record ConditionPage(
        int offset,
        int count,
        TaskCompletionSource<IReadOnlyList<ScenePropertySnapshot>> source,
        CancellationToken cancellationToken
    );

    private sealed record ConditionRead(
        ScriptAuthoringSession session,
        Guid typeID,
        long generation,
        byte[] state,
        Task<AuthoringElement> request
    ) {
        internal byte[] digest => SHA256.HashData(state);

        internal TaskCompletionSource published { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal List<ConditionPage> pages { get; } = [];

        internal Task<IReadOnlyList<ScenePropertySnapshot>> ReadAsync(
            int offset,
            int count,
            CancellationToken cancellationToken
        ) {
            var result = new TaskCompletionSource<IReadOnlyList<ScenePropertySnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
            pages.Add(new ConditionPage(offset, count, result, cancellationToken));
            return result.Task.WaitAsync(cancellationToken);
        }

        internal async Task CancelAsync()
        {
            published.TrySetCanceled();
            foreach (ConditionPage page in pages)
            {
                page.source.TrySetCanceled();
            }
            await ((Task)request).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}

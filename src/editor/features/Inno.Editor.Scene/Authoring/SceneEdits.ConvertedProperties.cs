using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    private PendingProperties? m_pendingProperties;

    private bool RequiresAuthoring(
        EngineObject target,
        string name
    ) {
        if (target is not (MissingGameBehavior or MissingGameSystem))
        {
            return false;
        }
        SceneObjectKind kind = target is MissingGameBehavior ? SceneObjectKind.Component : SceneObjectKind.System;
        return m_queries.FindDeclaration(GetElementType(target), kind) is { } declaration
               && m_queries.RequiresAuthoring(declaration, name);
    }

    private ValueTask<SceneEditResult> PrepareLocalPropertiesAsync(
        IReadOnlyList<EngineObject> targets,
        IReadOnlyList<ScenePropertyAssignment> assignments,
        string? mergeKey,
        CancellationToken cancellationToken
    ) {
        if (!targets.Any(target => assignments.Any(item => RequiresAuthoring(target, item.property))))
        {
            return ValueTask.FromResult(ApplyLocalProperties(targets, assignments, mergeKey, null, cancellationToken));
        }
        if (m_pendingProperties is not null || authoring is not { revision: { } generation } session)
        {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Rejected, "The script owner is unavailable or busy."));
        }
        List<ConvertedTarget> edits = [];
        foreach (EngineObject target in targets)
        {
            EditorObjectReference reference = EditorObjectReference.Capture(target);
            if (m_queries.CaptureAuthoringTarget(reference) is not { } snapshot)
            {
                return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.TargetUnavailable, "The property owner retired."));
            }
            var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (ScenePropertyAssignment item in assignments)
            {
                if (RequiresAuthoring(target, item.property))
                {
                    string? json = item.json;
                    if (item.componentName is { } name)
                    {
                        ScenePropertySnapshot row = m_queries.GetProperties(reference, count: 1000)
                            .Single(field => field.inspection.name == item.property);
                        JsonObject updated = JsonNode.Parse(row.json!)!.AsObject();
                        updated[name] = JsonNode.Parse(json!)![name]?.DeepClone();
                        json = updated.ToJsonString();
                    }
                    if (!changes.TryAdd(item.property, json))
                    {
                        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Rejected, "Duplicate property assignment."));
                    }
                }
            }
            AuthoringElement? element = null;
            if (changes.Count != 0)
            {
                using IDisposable scope = m_workspace.EnterSceneExecutionScope();
                List<AuthoringPropertyRequest> ordered = [];
                byte[] state = snapshot.element!.properties;
                foreach (ScenePropertyAssignment item in assignments)
                {
                    if (changes.TryGetValue(item.property, out string? replacement))
                    {
                        ordered.Add(new AuthoringPropertyRequest(item.property, replacement));
                        continue;
                    }
                    state = PrepareDetachedAssignment(target, item, state, m_workspace.pipeline.ForScope(AssetDeploymentScope.Runtime));
                    SerializationPropertySnapshot field = m_workspace.serialization.DecodePropertySnapshots(state)
                        .Single(value => value.name == item.property);
                    byte[] encoded = m_workspace.serialization.EncodePropertySnapshots([field]);
                    ordered.Add(new AuthoringPropertyRequest(item.property, snapshot: encoded));
                }
                element = snapshot.element with { requests = [.. ordered] };
            }
            edits.Add(new ConvertedTarget(reference, snapshot.revision, element));
        }
        var completion = new TaskCompletionSource<SceneEditResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        m_pendingProperties = new PendingProperties(
            session,
            generation,
            edits,
            [.. assignments],
            mergeKey,
            cancellation,
            completion,
            PrepareAsync(cancellation.Token)
        );
        return new ValueTask<SceneEditResult>(completion.Task);

        async Task<Dictionary<EditorObjectReference, AuthoringElement>> PrepareAsync(CancellationToken cancellationToken)
        {
            var prepared = new Dictionary<EditorObjectReference, AuthoringElement>();
            foreach (ConvertedTarget edit in edits)
            {
                if (edit.element is not null)
                {
                    prepared.Add(
                        edit.reference,
                        await session.PrepareElementAsync(generation, edit.element, cancellationToken).ConfigureAwait(false)
                    );
                }
            }
            return prepared;
        }
    }

    private void AdvanceConvertedProperties()
    {
        if (m_pendingProperties is not { } pending) return;
        if (!ReferenceEquals(authoring, pending.session) || pending.session.revision != pending.generation
            || pending.cancellation.IsCancellationRequested
        ) {
            CancelConvertedProperties();
            return;
        }
        if (!pending.preparation.IsCompleted) return;
        m_pendingProperties = null;
        using CancellationTokenSource cancellation = pending.cancellation;
        try
        {
            Dictionary<EditorObjectReference, AuthoringElement> converted = pending.preparation.GetAwaiter().GetResult();
            List<EngineObject> targets = [];
            foreach (ConvertedTarget edit in pending.targets)
            {
                if (m_queries.CaptureAuthoringTarget(edit.reference)?.revision != edit.revision
                    || FindLocalPropertyTarget(edit.reference) is not { } current
                ) {
                    pending.completion.SetResult(new SceneEditResult(SceneEditStatus.Conflict, "The property owner changed."));
                    return;
                }
                targets.Add(current);
            }
            pending.completion.SetResult(
                ApplyLocalProperties(targets, pending.assignments, pending.mergeKey, converted, cancellation.Token)
            );
        }
        catch (Exception error)
        {
            pending.completion.TrySetResult(new SceneEditResult(SceneEditStatus.Rejected, error.Message));
        }
    }

    private void CancelConvertedProperties()
    {
        if (m_pendingProperties is not { } pending) return;
        m_pendingProperties = null;
        pending.completion.TrySetResult(Canceled());
        _ = ReleaseAsync(pending);

        static async Task ReleaseAsync(PendingProperties pending)
        {
            using CancellationTokenSource cancellation = pending.cancellation;
            await Task.WhenAll(cancellation.CancelAsync(), pending.preparation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private sealed record ConvertedTarget(
        EditorObjectReference reference,
        long revision,
        AuthoringElement? element
    );

    private sealed record PendingProperties(
        ScriptAuthoringSession session,
        long generation,
        List<ConvertedTarget> targets,
        ScenePropertyAssignment[] assignments,
        string? mergeKey,
        CancellationTokenSource cancellation,
        TaskCompletionSource<SceneEditResult> completion,
        Task<Dictionary<EditorObjectReference, AuthoringElement>> preparation
    );
}

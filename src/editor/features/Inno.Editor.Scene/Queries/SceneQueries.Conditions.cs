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
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    private const int MAX_CONDITION_READS = 64;
    private readonly ConditionalWeakTable<EngineObject, ConditionResult> m_conditions = new();
    private readonly Dictionary<EditorObjectReference, ConditionRead> m_pendingConditions = [];

    private ulong m_conditionVersion;

    internal (ulong publication, long assets) conditionVersion => (m_conditionVersion, m_workspace.pipeline.revision);

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        if (m_pendingConditions.Count == 0) return;
        foreach ((EditorObjectReference reference, ConditionRead read) in m_pendingConditions.ToArray())
        {
            bool current = ReferenceEquals(authoring, read.session) && read.session.revision == read.generation;
            if (current && !read.request.IsCompleted) continue;

            m_pendingConditions.Remove(reference);
            m_conditionVersion++;
            if (!current || FindLocalTarget<EngineObject>(reference) is not { } target
                || target is not (MissingGameBehavior or MissingGameSystem)
            ) {
                _ = read.CancelAsync();
                continue;
            }
            string? error = read.request.Exception?.GetBaseException().Message;
            var result = new ConditionResult(
                read.generation,
                SHA256.HashData(read.state),
                m_conditionVersion,
                read.assets,
                read.request.IsCompletedSuccessfully && read.canEvaluate ? read.request.Result.visibility : null,
                error,
                read.request.IsCompletedSuccessfully ? read.request.Result.projected : null
            );
            m_conditions.AddOrUpdate(target, result);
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

    internal bool ConditionsChanged(
        EditorObjectReference reference,
        (ulong publication, long assets) version
    ) => FindLocalTarget<EngineObject>(reference) is { } target
         && m_conditions.TryGetValue(target, out ConditionResult? result)
         && (result.version > version.publication || result.assets != m_workspace.pipeline.revision);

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
        AuthoringField field,
        string name,
        bool readOnly,
        IReadOnlyDictionary<string, object?> values,
        Func<ConditionResult> computed
    ) {
        bool visible = field.visible;
        string tooltip = field.tooltip;
        foreach (AuthoringCondition condition in field.conditions)
        {
            if (!visible) break;
            if (values.ContainsKey(condition.member))
            {
                bool matches = m_inspectionMetadata.MatchesCondition(
                    values,
                    condition.member,
                    Enum.Parse<InspectorCondition>(condition.comparison),
                    condition.expected
                );
                visible = matches != condition.hide;
                continue;
            }
            ConditionResult result = computed();
            if (result.fields?.TryGetValue(name, out AuthoringField? resolved) == true)
            {
                visible = resolved.visible;
                tooltip = resolved.tooltip;
                break;
            }
            string diagnostic = result.error ?? $"Could not evaluate Inspector condition '{condition.member}'.";
            tooltip = field.tooltip.Length == 0 ? diagnostic : field.tooltip + Environment.NewLine + diagnostic;
        }
        return new InspectionPropertyState(
            name,
            field.label,
            tooltip,
            visible,
            readOnly || field.readOnly,
            field.minimum,
            field.maximum,
            field.conditions.Select(static condition => condition.member).ToArray()
        );
    }

    private ConditionResult ReadConditions(
        EngineObject target,
        Guid typeID,
        byte[] state,
        IReadOnlyDictionary<string, object?> values,
        IReadOnlyDictionary<string, string?>? requests
    ) {
        // Property projection resolves assets in the worker. Only scene links require the owning world.
        bool canEvaluate = !values.Values.Any(static value => value is GameObject);
        if (requests is null && !canEvaluate)
        {
            return new(error: "Computed Inspector conditions require references unavailable on the detached owner.");
        }
        if (authoring is not { revision: { } generation } session)
        {
            return new(error: "The authoring generation has retired.");
        }
        long assets = m_workspace.pipeline.revision;
        if (m_conditions.TryGetValue(target, out ConditionResult? result) && result.generation == generation && result.assets == assets
            && result.digest.AsSpan().SequenceEqual(SHA256.HashData(state))
        ) {
            return result;
        }
        EditorObjectReference reference = EditorObjectReference.Capture(target);
        if (!m_pendingConditions.ContainsKey(reference))
        {
            if (m_pendingConditions.Count >= MAX_CONDITION_READS)
            {
                return new(error: "The authoring inspection queue is full.");
            }
            var element = new AuthoringElement(typeID, state, new Dictionary<string, string>())
            {
                requests = requests?.Keys.Select(name => new AuthoringPropertyRequest(name)).ToArray() ?? []
            };
            Task<AuthoringElement> request = session.PrepareElementAsync(generation, element);
            m_pendingConditions.Add(reference, new ConditionRead(session, generation, assets, state, request, canEvaluate));
        }
        return new(error: "Waiting for the script to evaluate its Inspector conditions.");
    }

    private sealed record ConditionResult(
        long generation = 0,
        byte[]? digest = null,
        ulong version = 0,
        long assets = 0,
        IReadOnlyDictionary<string, AuthoringField>? fields = null,
        string? error = null,
        ScriptExecutionProperty[]? projected = null
    );

    private sealed record ConditionPage(
        int offset,
        int count,
        TaskCompletionSource<IReadOnlyList<ScenePropertySnapshot>> source,
        CancellationToken cancellationToken
    );

    private sealed record ConditionRead(
        ScriptAuthoringSession session,
        long generation,
        long assets,
        byte[] state,
        Task<AuthoringElement> request,
        bool canEvaluate
    ) {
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
            foreach (ConditionPage page in pages)
            {
                page.source.TrySetCanceled();
            }
            await ((Task)request).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}

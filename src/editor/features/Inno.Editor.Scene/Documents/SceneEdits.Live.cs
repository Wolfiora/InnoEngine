using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

using EditOwner = Inno.Editor.Scene.PlaySceneHistoryData.PropertyBinding;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    private LiveEdit? m_liveEdit;

    private EditorActionResult UpdateLiveEdit(
        EditorActionContext context,
        PlaySceneProjection remote,
        EditorObjectReference[] targets,
        ImmutableArray<ScriptExecutionScenePropertyEdit> properties,
        string key
    ) {
        if (remote.session.active is not { } identity || !remote.session.isRunning
            || !context.TryBindContinuousEdit(key, FinishLiveEdit)
        ) {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The running gesture has retired.");
        }
        if (m_liveEdit is not { } edit)
        {
            if (CapturePropertyBindings(remote, properties) is not { } bindings)
            {
                return EditorActionResult.Failure(EditorActionStatus.Unavailable, "A property owner has retired.");
            }
            edit = new LiveEdit(remote, identity, properties, bindings, remote.session.BeginPropertyEdit());
            m_liveEdit = edit;
        }
        if (edit.identity != identity || edit.commit.HasValue || edit.failure is not null
            || properties.Length != edit.original.Length
        ) {
            return edit.failure ?? EditorActionResult.Failure(EditorActionStatus.Conflict, "The edited selection changed.");
        }
        for (int index = 0; index < properties.Length; index++)
        {
            ScriptExecutionScenePropertyEdit initial = edit.original[index];
            ScriptExecutionScenePropertyEdit next = properties[index];
            if (initial.target != next.target || initial.change.name != next.change.name
                || initial.change.contract != next.change.contract
                || initial.change.expectedJson != next.change.expectedJson && edit.values[index] != next.change.expectedJson
            ) {
                return EditorActionResult.Failure(EditorActionStatus.Conflict, "The gesture changed its bindings.");
            }
        }
        if (edit.latest.IsDefault)
        {
            edit.lastAdmission = Stopwatch.GetTimestamp();
        }
        edit.latest = properties;
        return EditorActionResult.Success(targets);
    }

    private EditorActionResult FinishLiveEdit(bool commit)
    {
        if (m_liveEdit is not { } edit)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The gesture retired.");
        }
        edit.commit = commit;
        edit.lastAdmission = Stopwatch.GetTimestamp();
        edit.lease = m_interactions.history.ReserveIndependentChange();
        if (!commit)
        {
            edit.latest = default;
        }
        AdvanceLiveEdit();
        return edit.completion.Task.IsCompletedSuccessfully
               ? edit.completion.Task.Result
               : EditorActionResult.Pending(edit.completion.Task);
    }

    private void AdvanceLiveEdit()
    {
        if (m_liveEdit is not { } edit)
        {
            return;
        }
        if (edit.remote.session.active != edit.identity || m_workspace.playHierarchy != edit.remote)
        {
            RetireLiveEdit();
            return;
        }
        try
        {
            PumpLiveEdit(edit);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or System.IO.IOException)
        {
            edit.failure = EditorActionResult.Failure(EditorActionStatus.Failed, exception.Message);
            if (edit.commit.HasValue)
            {
                CompleteLiveEdit(edit);
            }
        }
    }

    private void PumpLiveEdit(LiveEdit edit)
    {
        if (edit.exchange is { } task)
        {
            if (!task.IsCompleted)
            {
                return;
            }
            edit.exchange = null;
            if (!task.IsCompletedSuccessfully)
            {
                edit.failure = EditorActionResult.Failure(
                    EditorActionStatus.Failed,
                    task.Exception?.GetBaseException().Message ?? "The running property edit was interrupted."
                );
            }
            else
            {
                ScriptExecutionSceneEditReceipt receipt = task.Result;
                SceneEditResult result = ToEditResult(receipt);
                if (!result.succeeded)
                {
                    edit.failure = EditorActionResult.Failure(EditorActionStatus.Conflict, result.message!);
                    edit.compensate = receipt.state is ScriptExecutionSceneEditState.Rejected or ScriptExecutionSceneEditState.Fault;
                }
                else if (!receipt.properties.IsDefaultOrEmpty)
                {
                    edit.requestID = receipt.requestID;
                    foreach (var applied in receipt.properties)
                    {
                        for (int i = 0; i < edit.original.Length; i++)
                        {
                            ScriptExecutionScenePropertyEdit item = edit.original[i];
                            if (item.target == applied.target && item.change.name == applied.change.name)
                            {
                                edit.values[i] = applied.change.json;
                                break;
                            }
                        }
                    }
                    edit.remote.PublishPropertyValues(receipt.properties);
                }
            }
        }
        bool cancel = edit.commit == false || edit.compensate;
        if (edit.restoring || edit.failure is not null && !edit.compensate || !cancel && edit.latest.IsDefault)
        {
            if (edit.commit.HasValue)
            {
                CompleteLiveEdit(edit);
            }
            return;
        }
        if (!edit.remote.session.canSubmitPropertyEdit)
        {
            if (Stopwatch.GetElapsedTime(edit.lastAdmission) > TimeSpan.FromSeconds(5))
            {
                edit.compensate = false;
                edit.failure = EditorActionResult.Failure(EditorActionStatus.Unavailable, "The property owner is busy.");
            }
            return;
        }

        bool changed = false;
        ImmutableArray<ScriptExecutionScenePropertyEdit>.Builder changes = ImmutableArray
            .CreateBuilder<ScriptExecutionScenePropertyEdit>(edit.original.Length);
        for (int i = 0; i < edit.original.Length; i++)
        {
            ScriptExecutionScenePropertyEdit entry = edit.original[i];
            string value = cancel ? entry.change.expectedJson : edit.latest[i].change.json;
            changed |= edit.values[i] != value;
            changes.Add(entry with { change = entry.change with { expectedJson = edit.values[i], json = value } });
        }
        edit.latest = default;
        if (!changed)
        {
            if (edit.commit.HasValue)
            {
                CompleteLiveEdit(edit);
            }
            return;
        }
        long sequence = edit.remote.NextEditSequence();
        var request = new ScriptExecutionSceneEdit(
            ScriptExecutionSceneEdit.CreateRequestID(sequence),
            sequence,
            ScriptExecutionSceneEditOperation.SetProperties,
            [],
            [],
            properties: changes.MoveToImmutable(),
            requireExactProperties: cancel
        );
        if (request.Encode().Length > ScriptExecutionFrame.SCENE_EDIT_BYTES_LIMIT)
        {
            edit.compensate = !cancel;
            edit.failure = EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "The gesture is too large.");
            return;
        }
        edit.restoring = cancel;
        edit.lastAdmission = Stopwatch.GetTimestamp();
        edit.exchange = edit.remote.session.ExchangeSceneEditAsync(edit.identity, request).AsTask();
    }

    private void CompleteLiveEdit(LiveEdit edit)
    {
        m_liveEdit = null;
        edit.checkpoint.Dispose();
        edit.lease?.Dispose();
        if (edit.commit == true && edit.failure is null)
        {
            ImmutableArray<ScriptExecutionScenePropertyEdit> changes = edit.original
                .Select((
                    entry,
                    i
                ) => entry with { change = entry.change with { json = edit.values[i] } })
                .Where(item => item.change.json != item.change.expectedJson)
                .ToImmutableArray();
            if (!changes.IsEmpty)
            {
                var receipt = new ScriptExecutionSceneEditReceipt(edit.requestID, ScriptExecutionSceneEditState.Applied, [], changes);
                PlaySceneHistoryData data = PlaySceneHistoryData.Capture(edit.identity, null, receipt, edit.bindings);
                m_interactions.history.RecordApplied(
                    "Change Properties",
                    new EditorHistoryChange(PlaySceneHistoryHandler.KIND, EditorHistoryPayload.FromBytes(data.Encode()))
                );
            }
        }
        edit.completion.TrySetResult(edit.failure ?? EditorActionResult.Success());
    }

    private void RetireLiveEdit()
    {
        if (m_liveEdit is { } edit)
        {
            m_liveEdit = null;
            edit.checkpoint.Dispose();
            edit.lease?.Dispose();
            edit.completion.TrySetResult(EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The Play world retired."));
        }
    }

    private sealed record LiveEdit(
        PlaySceneProjection remote,
        ScriptExecutionIdentity identity,
        ImmutableArray<ScriptExecutionScenePropertyEdit> original,
        ImmutableDictionary<ScriptExecutionSceneTarget, EditOwner> bindings,
        IDisposable checkpoint
    ) {
        internal readonly string[] values = original.Select(item => item.change.expectedJson).ToArray();
        internal readonly TaskCompletionSource<EditorActionResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Guid requestID;
        internal ImmutableArray<ScriptExecutionScenePropertyEdit> latest;
        internal Task<ScriptExecutionSceneEditReceipt>? exchange;
        internal long lastAdmission = Stopwatch.GetTimestamp();
        internal EditorActionResult? failure;
        internal IDisposable? lease;
        internal bool? commit;
        internal bool restoring;
        internal bool compensate;
    }
}

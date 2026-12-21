using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

public sealed partial class DataAssetDocuments
{
    private PendingCommand? m_command;

    internal AssetCommands Commands(
        Guid id,
        int offset,
        int count
    ) {
        AssetDraftDocuments<AssetObject>.Draft draft = m_drafts.RequireOpen(id);
        AuthoringDataType? declaration = EditorFor(id);
        return new AssetCommands(
            declaration?.commandGeneration ?? 0,
            draft.revision,
            draft.readOnly,
            declaration?.commands.Skip(offset).Take(count).ToArray() ?? []
        );
    }

    internal EditorActionResult Invoke(
        AssetInvocation request,
        CancellationToken cancellationToken
    ) {
        AssetDraftDocuments<AssetObject>.Draft draft = m_drafts.RequireOpen(request.assetID);
        if (m_command is not null || request.revision != draft.revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Another command is running or the draft has changed.");
        }
        if (EditorFor(draft.id) is not { } declaration || request.generation != declaration.commandGeneration)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The asset editor generation has changed.");
        }
        if (declaration.commands.FirstOrDefault(item => item.id == request.id) is not { } command
            || request.arguments is null
            || request.arguments.Length != command.parameters.Length
            || request.arguments.Any(value => value is null)
        ) {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Unknown asset command or invalid argument count.");
        }
        AssetDraftAssignment current = m_drafts.CaptureDraft(draft.id);
        var input = new AssetEditorInput { command = request.id, arguments = request.arguments };
        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var completion = new TaskCompletionSource<EditorActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        m_command = new PendingCommand(
            draft,
            current,
            input,
            request.generation,
            cancellation,
            completion,
            m_sources.EditAsync(draft.id, current.revision, current.data, draft.readOnly, input, cancellation.Token)
        );
        return EditorActionResult.Pending(completion.Task);
    }

    private AuthoringDataType? EditorFor(Guid id)
        => m_assets.TryGetInfo(id, out AssetInfo? info) && info is not null
           ? m_assets.dataTypes.FirstOrDefault(type => type.id == info.stableAssetTypeID)
           : null;

    private void CompleteCommand()
    {
        if (m_command is not { task.IsCompleted: true } command) return;
        m_command = null;
        using CancellationTokenSource cancellation = command.cancellation;
        try
        {
            AssetEditorPage page = command.task.GetAwaiter().GetResult();
            cancellation.Token.ThrowIfCancellationRequested();
            if (command.generation != EditorFor(command.draft.id)?.commandGeneration || command.draft.revision != command.current.revision)
            {
                command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Conflict, "The editor or draft changed."));
                return;
            }
            ApplyPage(command.draft, command.current, command.input, page, cancellation.Token);
            command.completion.SetResult(
                EditorActionResult.SuccessWithValues(new Dictionary<string, string>
                {
                    ["output"] = page.output ?? string.Empty,
                    ["revision"] = command.draft.revision.ToString("D")
                })
            );
        }
        catch (OperationCanceledException)
        {
            command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Canceled, "Asset command canceled."));
        }
        catch (Exception error)
        {
            command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Failed, error.Message));
        }
    }

    private void CancelCommand()
    {
        if (m_command is not { } command) return;
        m_command = null;
        command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Canceled, "Asset editor stopped."));
        command.cancellation.Cancel();
        _ = ReleaseCommandAsync(command);
    }

    private static async Task ReleaseCommandAsync(PendingCommand command)
    {
        using (command.cancellation)
        {
            await ((Task)command.task).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private sealed record PendingCommand(
        AssetDraftDocuments<AssetObject>.Draft draft,
        AssetDraftAssignment current,
        AssetEditorInput input,
        long generation,
        CancellationTokenSource cancellation,
        TaskCompletionSource<EditorActionResult> completion,
        Task<AssetEditorPage> task
    );
}

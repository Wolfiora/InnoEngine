using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    private PendingCommand? m_command;

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context) => AdvanceAuthoringCommand(context);

    internal IEnumerable<AuthoringCommandSnapshot> Commands(
        IEditorInteractionHost interactions,
        EditorObjectReference target
    ) {
        AuthoringManifest? manifest = authoring?.manifest;
        if (manifest is null || manifest.commands.Count == 0)
        {
            return [];
        }
        TargetSnapshot snapshot = CaptureTarget(interactions, target);
        return manifest.commands.Select(command => new AuthoringCommandSnapshot(
            command.id,
            command.title,
            manifest.revision,
            snapshot.revision
        ));
    }

    internal bool CanInvoke(AuthoringInvocation invocation)
        => m_command is null && authoring?.manifest is { } manifest && manifest.revision == invocation.generation
           && manifest.commands.Any(command => command.id == invocation.id);

    internal EditorActionResult Invoke(
        IEditorInteractionHost interactions,
        EditorObjectReference target,
        AuthoringInvocation invocation,
        CancellationToken cancellationToken
    ) {
        TargetSnapshot snapshot = CaptureTarget(interactions, target);
        if (invocation.revision != snapshot.revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The queried target has changed.");
        }
        var query = new AuthoringQuery(
            invocation.generation,
            invocation.revision,
            target.persistentID,
            snapshot.document,
            invocation.input
        );
        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var completion = new TaskCompletionSource<EditorActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        m_command = new PendingCommand(
            target,
            query,
            cancellation,
            completion,
            authoring!.ExecuteAsync(invocation.id, query, cancellation.Token)
        );
        return EditorActionResult.Pending(completion.Task);
    }

    private ScriptAuthoringSession? authoring
        => m_interactions.TryGetModule(out Inno.Editor.Scripting.IEditorAuthoring? module) ? module?.authoring : null;

    private void AdvanceAuthoringCommand(EditorContext context)
    {
        if (m_command is not { edits.IsCompleted: true } command)
        {
            return;
        }
        m_command = null;
        using CancellationTokenSource cancellation = command.cancellation;
        try
        {
            AuthoringEdit[] edits = command.edits.GetAwaiter().GetResult();
            cancellation.Token.ThrowIfCancellationRequested();
            TargetSnapshot snapshot = CaptureTarget(context.queries, command.target);
            if (authoring?.manifest?.revision != command.query.generation || snapshot.document != command.query.document)
            {
                command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Conflict, "The command is stale."));
                return;
            }
            if (edits.Length == 0)
            {
                command.completion.SetResult(EditorActionResult.Success(command.target));
                return;
            }
            var batch = new ScenePropertyAssignments
            {
                assignments = edits.Select(edit => new ScenePropertyAssignment
                {
                    property = edit.path,
                    valueContract = snapshot.properties[edit.path].contracts[0].contract,
                    json = edit.value
                }).ToArray()
            };
            EditorActionRequest request = context.actions.CreateRequest(SceneActionIDs.SET_PROPERTIES, batch, [command.target]);
            command.completion.SetResult(context.actions.Execute(request, cancellation.Token));
        }
        catch (OperationCanceledException)
        {
            command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Canceled, "Authoring command canceled."));
        }
        catch (Exception exception)
        {
            command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Failed, exception.Message));
        }
    }

    private void CancelAuthoringCommand()
    {
        if (m_command is { } command)
        {
            m_command = null;
            command.cancellation.Cancel();
            command.cancellation.Dispose();
            command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Canceled, "The project closed."));
        }
    }

    private TargetSnapshot CaptureTarget(
        IEditorQueries queries,
        EditorObjectReference target
    ) {
        EditorQueryResult result = queries.CaptureQuery(new EditorQueryRequest("scene/properties", [target], count: 1000));
        if (result.value is not IReadOnlyList<ScenePropertySnapshot> properties)
        {
            throw new InvalidOperationException(result.message);
        }
        string document = JsonSerializer.Serialize(
            properties.Select(
                static property => new
                {
                    property.inspection.name,
                    property.inspection.isReadOnly,
                    property.inspection.isVisible,
                    contract = property.contracts.FirstOrDefault()?.contract,
                    property.json
                }
            )
        );
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(document));
        return new TargetSnapshot(
            BinaryPrimitives.ReadInt64LittleEndian(hash) & long.MaxValue,
            document,
            properties.ToDictionary(static property => property.inspection.name, StringComparer.Ordinal)
        );
    }

    private sealed record TargetSnapshot(
        long revision,
        string document,
        Dictionary<string, ScenePropertySnapshot> properties
    );

    private sealed record PendingCommand(
        EditorObjectReference target,
        AuthoringQuery query,
        CancellationTokenSource cancellation,
        TaskCompletionSource<EditorActionResult> completion,
        Task<AuthoringEdit[]> edits
    );
}

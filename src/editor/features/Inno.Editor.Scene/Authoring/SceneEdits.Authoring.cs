using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Editor.Scripting;
using Inno.Scene;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    private const string PROPERTY_COMMAND_PREFIX = "property/";

    private PendingAuthoringCommand? m_authoringCommand;

    internal SceneEditResult? CheckAuthoringCommand(
        EditorObjectReference target,
        AuthoringInvocation invocation
    ) => PrepareAuthoringCommand(target, invocation, out _, out _);

    internal ValueTask<SceneEditResult> InvokeAuthoringCommandAsync(
        EditorObjectReference target,
        AuthoringInvocation invocation,
        CancellationToken cancellationToken
    ) {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (PrepareAuthoringCommand(target, invocation, out var session, out var snapshot) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        var query = new AuthoringQuery(
            invocation.generation,
            invocation.revision,
            target.persistentID,
            snapshot!.document,
            invocation.input
        );
        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var completion = new TaskCompletionSource<SceneEditResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        m_authoringCommand = new(
            target,
            session!,
            query,
            cancellation,
            completion,
            PrepareAuthoringResultAsync(session!, invocation.id, query, snapshot.element, cancellation.Token)
        );
        return new(completion.Task);
    }

    private ScriptAuthoringSession? authoring
        => m_interactions.TryGetModule(out IEditorAuthoring? module) ? module?.authoring : null;

    private SceneEditResult? PrepareAuthoringCommand(
        EditorObjectReference target,
        AuthoringInvocation invocation,
        out ScriptAuthoringSession? session,
        out SceneQueries.AuthoringTargetSnapshot? snapshot
    ) {
        session = authoring;
        snapshot = null;
        if (m_authoringCommand is not null)
        {
            return new(SceneEditStatus.Rejected, "An authoring command is already running.");
        }
        if (session?.manifest is not { } manifest || manifest.revision != invocation.generation)
        {
            return new(SceneEditStatus.Conflict, "The authoring command generation is no longer current.");
        }
        snapshot = m_queries.CaptureAuthoringTarget(target);
        if (snapshot is null)
        {
            return new(SceneEditStatus.TargetUnavailable, "The target is not in the editable authoring world.");
        }
        if (snapshot.revision != invocation.revision)
        {
            return new(SceneEditStatus.Conflict, "The queried target has changed.");
        }
        bool declared = snapshot.element is { } element
                        ? invocation.id.StartsWith(PROPERTY_COMMAND_PREFIX, StringComparison.Ordinal)
                          && manifest.types.Any(type => (
                              type.id == element.typeID
                              && type.properties.ContainsKey(invocation.id[PROPERTY_COMMAND_PREFIX.Length..])
                          ))
                        : manifest.commands.Any(command => command.id == invocation.id);
        return declared ? null : new SceneEditResult(SceneEditStatus.Rejected, "The command is not declared for this target.");
    }

    private void AdvanceAuthoringCommand()
    {
        if (m_authoringCommand is not { preparation.IsCompleted: true } command)
        {
            return;
        }
        using CancellationTokenSource cancellation = command.cancellation;
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            command.completion.SetResult(ApplyAuthoringResult(command, cancellation.Token));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            command.completion.TrySetResult(Canceled());
        }
        catch (Exception exception)
        {
            command.completion.TrySetResult(new SceneEditResult(SceneEditStatus.Fault, exception.Message));
        }
        finally
        {
            _ = command.preparation.Exception;
            m_authoringCommand = null;
        }
    }

    private SceneEditResult ApplyAuthoringResult(
        PendingAuthoringCommand command,
        CancellationToken cancellationToken
    ) {
        if (!ReferenceEquals(authoring, command.session)
            || command.session.manifest?.revision != command.query.generation
            || m_queries.CaptureAuthoringTarget(command.target) is not { } snapshot
            || snapshot.document != command.query.document
        ) {
            return new(SceneEditStatus.Conflict, "The authoring command is stale.");
        }
        PreparedAuthoringResult prepared = command.preparation.GetAwaiter().GetResult();
        cancellationToken.ThrowIfCancellationRequested();
        EngineObject target = ResolveLocalTarget<EngineObject>(m_workspace.world, command.target);
        if (prepared.element is { } candidate)
        {
            return new SceneEditResult(ApplySerializedProperties(target, candidate) ? SceneEditStatus.Applied : SceneEditStatus.NoChange);
        }
        if (prepared.edits.Length == 0)
        {
            return new(SceneEditStatus.NoChange);
        }
        var assignments = new List<ScenePropertyAssignment>(prepared.edits.Length);
        foreach (AuthoringEdit edit in prepared.edits)
        {
            if (!snapshot.properties.TryGetValue(edit.path, out ScenePropertySnapshot? property)
                || property.contracts.FirstOrDefault() is not { } contract
            ) {
                return new(SceneEditStatus.Rejected, "The command addresses a property outside the queried target document.");
            }
            assignments.Add(new ScenePropertyAssignment
            {
                property = edit.path,
                valueContract = contract.contract,
                json = edit.value
            });
        }
        return ApplyLocalProperties([target], assignments, mergeKey: null, cancellationToken);
    }

    private void CancelAuthoringCommand()
    {
        if (m_authoringCommand is { } command)
        {
            m_authoringCommand = null;
            command.completion.TrySetResult(Canceled());
            _ = ReleaseCanceledAuthoringCommandAsync(command);
        }
    }

    private static async Task<PreparedAuthoringResult> PrepareAuthoringResultAsync(
        ScriptAuthoringSession session,
        string id,
        AuthoringQuery query,
        AuthoringElement? element,
        CancellationToken cancellationToken
    ) {
        if (element is null)
        {
            AuthoringEdit[] edits = await session.ExecuteAsync(id, query, cancellationToken).ConfigureAwait(false);
            return new(edits, null);
        }
        var edit = new AuthoringEdit(id[PROPERTY_COMMAND_PREFIX.Length..], query.input);
        AuthoringElement result = await session.PrepareElementAsync(query.generation, element, [edit], cancellationToken)
            .ConfigureAwait(false);
        return new([], result);
    }

    private static async Task ReleaseCanceledAuthoringCommandAsync(PendingAuthoringCommand command)
    {
        using CancellationTokenSource cancellation = command.cancellation;
        Task retired = Task.WhenAll(cancellation.CancelAsync(), command.preparation);
        await retired.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private sealed record PreparedAuthoringResult(
        AuthoringEdit[] edits,
        AuthoringElement? element
    );

    private sealed record PendingAuthoringCommand(
        EditorObjectReference target,
        ScriptAuthoringSession session,
        AuthoringQuery query,
        CancellationTokenSource cancellation,
        TaskCompletionSource<SceneEditResult> completion,
        Task<PreparedAuthoringResult> preparation
    );
}

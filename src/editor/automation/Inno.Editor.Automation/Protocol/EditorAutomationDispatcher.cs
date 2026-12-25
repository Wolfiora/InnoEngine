using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

/// <summary>
/// Maps one client's neutral requests to the Editor's existing action, query and History owners.
/// </summary>
/// <remarks>
/// Construct, dispatch and dispose on one Editor owner thread. The transport owns session admission and duplicate-request
/// handling before calling this dispatcher. Dispose cancels this client's unfinished edit; committed edits remain in History.
/// No alternate editing implementations or object-reflection protocol is provided.
/// </remarks>
public sealed class EditorAutomationDispatcher : IDisposable
{
    private readonly EditorAutomationOperations m_editorAutomationOperations = new();
    private readonly EditorAutomationProtocol m_editorAutomationProtocol = new();
    private readonly Guid m_sessionID;
    private readonly IEditorInteractionHost m_interactions;
    private readonly EditorActionClient m_client;
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private bool m_disposed;

    /// <summary>
    /// Opens a client against an active Editor's shared authoring services.
    /// </summary>
    /// <param name="sessionID">
    /// Nonempty identity of this live host, never reused by a later host.
    /// </param>
    /// <param name="interactions">
    /// Borrowed action/query owner, which must outlive this client.
    /// </param>
    public EditorAutomationDispatcher(
        Guid sessionID,
        IEditorInteractionHost interactions
    ) {
        if (sessionID == Guid.Empty)
        {
            throw new ArgumentException("A live session identity is required.", nameof(sessionID));
        }
        ArgumentNullException.ThrowIfNull(interactions);
        m_sessionID = sessionID;
        m_interactions = interactions;
        m_client = interactions.CreateClient();
    }

    /// <summary>
    /// Dispatches an already admitted request on the Editor thread and returns only neutral values.
    /// </summary>
    /// <param name="request">
    /// Owned decoded input whose version, session and request identity are revalidated.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels execution; cancellation of an update rolls back the client's whole pending edit.
    /// </param>
    /// <returns>
    /// The shared action result, a query snapshot or a structured rejection. An action that finishes on a later
    /// Editor frame reports <c>Running</c>; use <see cref="DispatchAsync"/> to receive its final outcome.
    /// </returns>
    public EditorAutomationResponse Dispatch(
        EditorAutomationRequest request,
        CancellationToken cancellationToken = default
    ) {
        Task<EditorAutomationResponse> response = DispatchAsync(request, cancellationToken);
        return response.IsCompleted
               ? response.GetAwaiter().GetResult()
               : Reply(request, "Running", "The action finishes on a later Editor frame; DispatchAsync reports its outcome.");
    }

    /// <summary>
    /// Dispatches an already admitted request on the Editor thread and completes when its outcome is final.
    /// </summary>
    /// <param name="request">
    /// Owned decoded input whose version, session and request identity are revalidated.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels execution; cancellation of an update rolls back the client's whole pending edit, and cancellation of
    /// an action finishing on a later frame ends its wait.
    /// </param>
    /// <returns>
    /// A task completed during this call for immediate outcomes, or on the Editor thread during a later frame for
    /// actions that wait for Editor work such as rendering. An opened or queried active edit is a successful
    /// request; the edit state remains in the response data.
    /// </returns>
    public Task<EditorAutomationResponse> DispatchAsync(
        EditorAutomationRequest request,
        CancellationToken cancellationToken = default
    ) => ToResponseAsync(DispatchReplyAsync(request, cancellationToken));

    /// <summary>
    /// Cancels unfinished client edits before releasing ownership. Successful repeated disposal is harmless.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        EnsureOwner();
        m_client.Dispose();
        m_disposed = true;
    }

    internal Task<EditorAutomationReply> DispatchReplyAsync(
        EditorAutomationRequest request,
        CancellationToken cancellationToken
    ) {
        Task<EditorAutomationReply>? completion = null;
        EditorActionArtifact? payload = null;
        EditorAutomationResponse response = DispatchNow(request, ref completion, ref payload, cancellationToken);
        return completion ?? Task.FromResult(new EditorAutomationReply(response, payload));
    }

    internal EditorAutomationResponse DispatchActions(EditorAutomationRequest request)
        => Success(request, DescribeActions());

    internal EditorAutomationResponse DispatchDescribe(EditorAutomationRequest request)
        => Success(request, DescribeActions(request.action));

    internal EditorAutomationResponse DispatchQueries(EditorAutomationRequest request)
        => Success(request, m_interactions.DescribeQueries(request.query.Length == 0 ? null : request.query));

    internal EditorAutomationOperationDispatchResult DispatchExecute(
        EditorAutomationRequest request,
        CancellationToken cancellationToken
    ) => DispatchAction(request, Execute(request, null, request.operationID, cancellationToken));

    internal EditorAutomationResponse DispatchBegin(EditorAutomationRequest request)
        => ActionReply(request, m_client.BeginEdit(request.name, allowPreview: true));

    internal EditorAutomationOperationDispatchResult DispatchCommit(EditorAutomationRequest request)
        => DispatchAction(request, m_client.Commit(request.operationID));

    internal EditorAutomationOperationDispatchResult DispatchCancel(EditorAutomationRequest request)
        => DispatchAction(request, m_client.Cancel(request.operationID));

    internal EditorAutomationResponse DispatchOperation(EditorAutomationRequest request)
        => ActionReply(request, m_client.GetOperation(request.operationID));

    internal EditorAutomationResponse DispatchBatch(
        EditorAutomationRequest request,
        CancellationToken cancellationToken
    ) => Batch(request, cancellationToken);

    internal EditorAutomationResponse DispatchEvents(EditorAutomationRequest request)
        => Success(request, m_interactions.eventJournal.Read(request.after, request.kinds, request.count));

    internal EditorAutomationOperationDispatchResult DispatchQuery(EditorAutomationRequest request)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(request.offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(request.count, 1000);
        EditorQueryResult result = m_interactions.CaptureQuery(
            new EditorQueryRequest(
                request.query,
                ResolveTargets(request, null),
                request.arguments?.GetRawText(),
                request.offset,
                request.count,
                request.expectedGeneration == Guid.Empty ? null : request.expectedGeneration
            )
        );
        return new(QueryReply(request, result), result.completion is { } pending ? CompleteQueryAsync(request, pending) : null);
    }

    private EditorActionDescriptor[] DescribeActions(string? action = null)
        => m_interactions.Describe(action).Where(item => !item.presentationOnly).ToArray();

    private EditorAutomationResponse DispatchNow(
        EditorAutomationRequest request,
        ref Task<EditorAutomationReply>? completion,
        ref EditorActionArtifact? payload,
        CancellationToken cancellationToken
    ) {
        EnsureOwner();
        ArgumentNullException.ThrowIfNull(request);
        if (request.protocolVersion != EditorAutomationProtocol.PROTOCOL_VERSION
            || request.sessionID != m_sessionID || request.requestID == Guid.Empty
        ) {
            return Reply(request, "InvalidRequest", "The protocol version, session or request identity is invalid.");
        }
        try
        {
            ValidateShape(request);
            EditorAutomationOperationDescriptor? operation = m_editorAutomationOperations.Find(request.operation);
            if (cancellationToken.IsCancellationRequested && operation?.dispatchWhenCanceled != true)
            {
                return Reply(request, "Canceled", "The request was canceled before dispatch.");
            }
            if (operation?.dispatch is not EditorAutomationOperationHandler dispatch)
            {
                return Reply(request, "InvalidRequest", "The automation operation is unknown.");
            }
            EditorAutomationOperationDispatchResult result = dispatch(this, request, cancellationToken);
            completion = result.completion;
            payload = result.payload;
            return result.response;
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is not null)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Reply(request, "Canceled", "The operation was canceled.");
        }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        {
            if (m_editorAutomationOperations.Find(request.operation)?.cancelRunningOperationOnArgumentFailure == true
                && request.operationID != Guid.Empty
                && m_client.GetOperation(request.operationID).status == EditorActionStatus.Running
            ) {
                EditorActionResult canceled = m_client.Cancel(request.operationID);
                if (!canceled.succeeded)
                {
                    return ActionReply(request, canceled);
                }
            }
            return Reply(request, "InvalidArguments", exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return Reply(request, "Unavailable", exception.Message);
        }
    }

    private async Task<EditorAutomationReply> CompleteQueryAsync(
        EditorAutomationRequest request,
        Task<EditorQueryResult> pending
    ) => new(QueryReply(request, await pending.ConfigureAwait(false)));

    private EditorAutomationResponse QueryReply(
        EditorAutomationRequest request,
        EditorQueryResult result
    ) => result.succeeded
         ? Reply(
             request,
             "Succeeded",
             string.Empty,
             EditorAutomationProtocol.CaptureQueryResult(result.value, result.valueType!, m_sessionID)
         )
         : Reply(request, result.status.ToString(), result.message);

    private string ResolveArgumentContract(EditorAutomationRequest request)
    {
        if (request.argumentContract.Length != 0)
        {
            return request.argumentContract;
        }
        string[] contracts = DescribeActions(request.action)
            .Where(candidate => candidate.area.Length == 0 || candidate.area == request.area)
            .Select(static candidate => candidate.argumentContract)
            .Where(static contract => contract.Length != 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        // An omitted contract is only unambiguous when exactly one declaration of the action takes an argument.
        return contracts.Length == 1
               ? contracts[0]
               : throw new ArgumentException(
                   contracts.Length == 0
                   ? $"Action '{request.action}' takes no argument."
                   : $"Action '{request.action}' has several argument contracts; choose one of: {string.Join(", ", contracts)}."
               );
    }

    private EditorActionResult Execute(
        EditorAutomationRequest request,
        IReadOnlyDictionary<string, EditorActionResult>? results,
        Guid operationID,
        CancellationToken cancellationToken
    ) {
        if (m_interactions.Describe(request.action).Any(item => item.presentationOnly))
        {
            return EditorActionResult.Failure(EditorActionStatus.NotFound, "Desktop view commands are not automation actions.");
        }
        IReadOnlyList<EditorObjectReference> targets = ResolveTargets(request, results);
        if (request.arguments is null && request.argumentContract.Length != 0)
        {
            throw new ArgumentException("An argument contract requires an argument value.");
        }
        EditorActionRequest action = request.arguments is JsonElement arguments
                                     ? new EditorActionRequest(
                                         request.action,
                                         ResolveArgumentContract(request),
                                         arguments.GetRawText(),
                                         targets,
                                         request.area,
                                         request.expectedGeneration
                                     )
                                     : new EditorActionRequest(request.action, targets, request.area, request.expectedGeneration);
        return operationID == Guid.Empty
               ? m_client.Execute(action, cancellationToken)
               : m_client.Update(operationID, action, cancellationToken);
    }

    private EditorAutomationOperationDispatchResult DispatchAction(
        EditorAutomationRequest request,
        EditorActionResult result
    ) {
        EditorAutomationReply reply = ExecutionReply(request, result);
        return new EditorAutomationOperationDispatchResult(
            reply.receipt,
            result.completion is { } task ? CompleteAsync(request, task) : null,
            reply.payload
        );
    }

    private EditorAutomationResponse Batch(
        EditorAutomationRequest request,
        CancellationToken cancellationToken
    ) {
        if (request.steps is not { Length: > 0 and <= 100 } || request.operationID != Guid.Empty)
        {
            throw new ArgumentException("A batch requires one through one hundred steps and owns a new edit.");
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (EditorAutomationRequest step in request.steps)
        {
            if (step is not null)
            {
                ValidateShape(step);
            }
            if (step is null || step.operation != "execute" || step.operationID != Guid.Empty || string.IsNullOrWhiteSpace(step.name)
                || names.Contains(step.name) || step.steps.Length != 0
                || step.targets.Any(target => target.result.Length != 0 && !names.Contains(target.result))
            ) {
                throw new ArgumentException("Batch steps require unique names, preceding results and transactional execute operations.");
            }
            string argumentContract = step.arguments is null ? step.argumentContract : ResolveArgumentContract(step);
            EditorActionDescriptor[] candidates = DescribeActions(step.action)
                .Where(candidate => candidate.argumentContract == argumentContract)
                .ToArray();
            if (candidates.Length == 0 || candidates.Any(static candidate => !candidate.transactional))
            {
                return Reply(request, "Unavailable", $"Action '{step.action}' cannot join a reversible batch.");
            }
            names.Add(step.name);
        }
        EditorActionResult started = m_client.BeginEdit(request.name);
        if (started.operationID == Guid.Empty)
        {
            return ActionReply(request, started);
        }
        var results = new Dictionary<string, EditorActionResult>(StringComparer.Ordinal);
        try
        {
            foreach (EditorAutomationRequest step in request.steps)
            {
                EditorActionResult result = Execute(step, results, started.operationID, cancellationToken);
                if (!result.succeeded)
                {
                    return ActionReply(request, result);
                }
                results.Add(step.name, result);
            }
            EditorActionResult committed = m_client.Commit(started.operationID);
            return committed.succeeded ? Success(request, results) : ActionReply(request, committed);
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is not null)
        {
            throw;
        }
        catch
        {
            EditorActionResult canceled = m_client.Cancel(started.operationID);
            if (!canceled.succeeded)
            {
                return ActionReply(request, canceled);
            }
            throw;
        }
    }

    private IReadOnlyList<EditorObjectReference> ResolveTargets(
        EditorAutomationRequest request,
        IReadOnlyDictionary<string, EditorActionResult>? results
    ) {
        if (request.targets is null || request.targets.Length > 1000)
        {
            throw new ArgumentException("A request requires a bounded target array.");
        }
        var references = new EditorObjectReference[request.targets.Length];
        for (int index = 0; index < references.Length; index++)
        {
            EditorAutomationTarget target = request.targets[index] ?? throw new ArgumentException("A target cannot be null.");
            if (!string.IsNullOrEmpty(target.result))
            {
                if (target.sessionID != Guid.Empty || target.domain != 0 || target.runtimeID != 0
                    || target.persistentID != Guid.Empty || results is null
                    || !results.TryGetValue(target.result, out EditorActionResult? prior)
                    || target.index < 0 || target.index >= prior.objects.Count
                ) {
                    throw new ArgumentException("A result target must name an existing preceding action object.");
                }
                target = EditorAutomationTarget.Capture(prior.objects[target.index], m_sessionID);
            }
            else if (target.sessionID != m_sessionID)
            {
                throw new ArgumentException("The target address was issued by a different Editor session.");
            }
            if (!m_interactions.TryResolveObjectReference(target.domain, target.runtimeID, target.persistentID, out references[index]))
            {
                throw new ArgumentException("The exact target is unavailable in this Editor session.");
            }
        }
        return references;
    }

    private async Task<EditorAutomationReply> CompleteAsync(
        EditorAutomationRequest request,
        Task<EditorActionResult> completion
    ) {
        try
        {
            EditorActionResult result = await completion.ConfigureAwait(false);
            return result.status == EditorActionStatus.Running
                   ? new EditorAutomationReply(Reply(request, "Failed", "The action's completion reported another running result."))
                   : ExecutionReply(request, result);
        }
        catch (OperationCanceledException)
        {
            return new EditorAutomationReply(Reply(request, "Canceled", "The operation was canceled."));
        }
    }

    private EditorAutomationResponse ActionReply(
        EditorAutomationRequest request,
        EditorActionResult result
    ) {
        string status = result.status == EditorActionStatus.Running && result.operationID != Guid.Empty
                        ? "Succeeded"
                        : result.status.ToString();
        return Reply(request, status, result.message, EditorAutomationProtocol.Capture(result, m_sessionID));
    }

    private EditorAutomationReply ExecutionReply(
        EditorAutomationRequest request,
        EditorActionResult result
    ) {
        EditorAutomationResponse response;
        try
        {
            response = ActionReply(request, result);
        }
        catch
        {
            result.artifact?.DiscardBufferedBytes();
            throw;
        }
        if (result.artifact is not EditorActionArtifact artifact)
        {
            return new EditorAutomationReply(response);
        }
        var resultArtifact = new EditorAutomationArtifact(artifact.mediaType, artifact.byteCount, null);
        if (artifact.bytes.IsEmpty)
        {
            return new EditorAutomationReply(
                response with
                {
                    artifact = EditorAutomationProtocol.Omit(
                        resultArtifact,
                        artifact.byteCount == 0
                        ? EditorAutomationArtifactOmissionReason.ReadFailure
                        : EditorAutomationArtifactOmissionReason.QuotaExhausted
                    )
                }
            );
        }
        return new EditorAutomationReply(response with { artifact = resultArtifact }, artifact);
    }

    private EditorAutomationResponse Success<T>(
        EditorAutomationRequest request,
        T value
    ) => Reply(request, "Succeeded", string.Empty, EditorAutomationProtocol.Capture(value, m_sessionID));

    private EditorAutomationResponse Reply(
        EditorAutomationRequest request,
        string status,
        string message,
        JsonElement? data = null
    ) => new()
    {
        requestID = request.requestID,
        sessionID = m_sessionID,
        status = status,
        message = message,
        data = data
    };

    private void EnsureOwner()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (Environment.CurrentManagedThreadId != m_ownerThread)
        {
            throw new InvalidOperationException("Automation dispatch requires the Editor owner thread.");
        }
    }

    private async Task<EditorAutomationResponse> ToResponseAsync(Task<EditorAutomationReply> completion)
    {
        EditorAutomationReply reply = await completion.ConfigureAwait(false);
        return m_editorAutomationProtocol.ToInlineResponse(reply);
    }

    private static void ValidateShape(EditorAutomationRequest request)
    {
        if (request.operation is null || request.action is null || request.argumentContract is null || request.area is null
            || request.query is null || request.name is null || request.targets is null || request.targets.Length > 1000
            || request.steps is null || request.steps.Length > 100
            || request.kinds is null || request.kinds.Length > 16 || request.kinds.Any(string.IsNullOrWhiteSpace)
            || request.targets.Any(static target => target is null || target.result is null)
        ) {
            throw new ArgumentException("The request contains null or oversized protocol fields.");
        }
    }
}

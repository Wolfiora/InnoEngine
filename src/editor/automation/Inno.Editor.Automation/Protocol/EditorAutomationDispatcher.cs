using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Inno.Core.Execution;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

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
    private readonly Guid m_sessionID;
    private readonly EditorInteractions m_interactions;
    private readonly SceneQueries m_scenes;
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
    /// <param name="scenes">
    /// Borrowed current scene query module, valid for this dispatcher's generation.
    /// </param>
    public EditorAutomationDispatcher(
        Guid sessionID,
        EditorInteractions interactions,
        SceneQueries scenes
    ) {
        if (sessionID == Guid.Empty)
        {
            throw new ArgumentException("A live session identity is required.", nameof(sessionID));
        }
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(scenes);
        m_sessionID = sessionID;
        m_interactions = interactions;
        m_scenes = scenes;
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
    /// The shared action result, a query snapshot or a structured rejection.
    /// </returns>
    public EditorAutomationResponse Dispatch(
        EditorAutomationRequest request,
        CancellationToken cancellationToken = default
    ) {
        EnsureOwner();
        ArgumentNullException.ThrowIfNull(request);
        if (request.protocolVersion != 1 || request.sessionID != m_sessionID || request.requestID == Guid.Empty)
        {
            return Reply(request, "InvalidRequest", "The protocol version, session or request identity is invalid.");
        }
        try
        {
            ValidateShape(request);
            if (cancellationToken.IsCancellationRequested && request.operation != "execute")
            {
                return Reply(request, "Canceled", "The request was canceled before dispatch.");
            }
            return request.operation switch
            {
                "actions" => Success(request, m_interactions.Describe()),
                "describe" => Success(request, m_interactions.Describe(request.action)),
                "query" => Query(request),
                "execute" => ActionReply(request, Execute(request, null, request.operationID, cancellationToken)),
                "begin" => ActionReply(request, m_client.BeginEdit(request.name)),
                "commit" => ActionReply(request, m_client.Commit(request.operationID)),
                "cancel" => ActionReply(request, m_client.Cancel(request.operationID)),
                "operation" => ActionReply(request, m_client.GetOperation(request.operationID)),
                "batch" => Batch(request, cancellationToken),
                _ => Reply(request, "InvalidRequest", "The automation operation is unknown.")
            };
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
            if (request.operation == "execute" && request.operationID != Guid.Empty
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

    private EditorAutomationResponse Query(EditorAutomationRequest request)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(request.offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(request.count, 1000);
        return request.query switch
        {
            "selection" => Success(request, m_interactions.GetSelection()),
            "history" => Success(request, m_interactions.GetHistory()),
            "previews" => m_interactions.TryGetModule(out IEditorPreviewSessions? previews)
                          ? Success<IReadOnlyList<EditorPreviewSnapshot>>(
                              request,
                              previews!.Capture().Skip(request.offset).Take(request.count).ToArray()
                          )
                          : Reply(request, "Unavailable", "This product has no isolated scene preview service."),
            "documents" => Success(request, m_interactions.GetDocuments(request.offset, request.count)),
            "panels" => Success(request, m_interactions.GetPanels(request.offset, request.count)),
            "diagnostics" => Success(
                request,
                request.typeID == Guid.Empty
                ? m_interactions.GetDiagnostics(request.offset, request.count)
                : m_interactions.GetDiagnosticsForType(request.typeID, request.offset, request.count)
            ),
            "scenes" => Success(request, m_scenes.GetScenes(request.offset, request.count)),
            "objects" => Success(request, m_scenes.GetObjects(SingleTarget(request), request.offset, request.count)),
            "components" => Success(request, m_scenes.GetComponents(SingleTarget(request), request.offset, request.count)),
            "systems" => Success(request, m_scenes.GetSystems(SingleTarget(request), request.offset, request.count)),
            "types" => Success(request, m_scenes.GetTypes(request.kind, request.offset, request.count)),
            "properties" => Success(request, m_scenes.GetProperties(SingleTarget(request), request.offset, request.count)),
            "assets" => Success(request, m_scenes.GetAssets(request.offset, request.count)),
            _ => Reply(request, "InvalidRequest", "The query is unknown.")
        };
    }

    private EditorActionResult Execute(
        EditorAutomationRequest request,
        IReadOnlyDictionary<string, EditorActionResult>? results,
        Guid operationID,
        CancellationToken cancellationToken
    ) {
        IReadOnlyList<EditorObjectReference> targets = ResolveTargets(request, results);
        if (request.arguments is null && request.argumentContract.Length != 0)
        {
            throw new ArgumentException("An argument contract requires an argument value.");
        }
        EditorActionRequest action = request.arguments is JsonElement arguments
                                     ? new EditorActionRequest(
                                         request.action,
                                         request.argumentContract,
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
            EditorActionDescriptor[] candidates = m_interactions.Describe(step.action)
                .Where(candidate => candidate.argumentContract == step.argumentContract)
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

    private EditorObjectReference SingleTarget(EditorAutomationRequest request)
    {
        IReadOnlyList<EditorObjectReference> targets = ResolveTargets(request, null);
        return targets.Count == 1 ? targets[0] : throw new ArgumentException("This query requires exactly one explicit target.");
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
                if (target.domain != 0 || target.runtimeID != 0 || target.persistentID != Guid.Empty || results is null
                    || !results.TryGetValue(target.result, out EditorActionResult? prior)
                    || target.index < 0 || target.index >= prior.objects.Count
                ) {
                    throw new ArgumentException("A result target must name an existing preceding action object.");
                }
                target = EditorAutomationTarget.Capture(prior.objects[target.index]);
            }
            if (!m_interactions.TryResolveObjectReference(target.domain, target.runtimeID, target.persistentID, out references[index]))
            {
                throw new ArgumentException("The exact target is unavailable in this Editor session.");
            }
        }
        return references;
    }

    private EditorAutomationResponse ActionReply(
        EditorAutomationRequest request,
        EditorActionResult result
    ) => Reply(request, result.status.ToString(), result.message, EditorAutomationProtocol.Capture(result));

    private EditorAutomationResponse Success<T>(
        EditorAutomationRequest request,
        T value
    ) => Reply(request, "Succeeded", string.Empty, EditorAutomationProtocol.Capture(value));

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

    private static void ValidateShape(EditorAutomationRequest request)
    {
        if (request.operation is null || request.action is null || request.argumentContract is null || request.area is null
            || request.query is null || request.name is null || request.targets is null || request.targets.Length > 1000
            || request.steps is null || request.steps.Length > 100
            || request.targets.Any(static target => target is null || target.result is null)
        ) {
            throw new ArgumentException("The request contains null or oversized protocol fields.");
        }
    }
}

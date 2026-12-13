using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

internal sealed class EditorAutomationOperations
{
    private readonly Dictionary<string, EditorAutomationOperationDescriptor> m_byName;

    internal EditorAutomationOperations()
    {
        string[] executeProperties =
        [
            nameof(EditorAutomationRequest.action),
            nameof(EditorAutomationRequest.arguments),
            nameof(EditorAutomationRequest.argumentContract),
            nameof(EditorAutomationRequest.targets),
            nameof(EditorAutomationRequest.area),
            nameof(EditorAutomationRequest.expectedGeneration)
        ];

        EditorAutomationOperationDescriptor[] operations =
        [
            new EditorAutomationOperationDescriptor(
                "actions",
                "Lists every Editor action with its description, contracts, source and catalog generation.",
                [],
                null,
                false,
                false,
                (
                    dispatcher,
                    request,
                    _
                ) => Immediate(dispatcher.DispatchActions(request))
            ),
            new EditorAutomationOperationDescriptor(
                "describe",
                "Describes one Editor action, including its argument parameter contracts.",
                [nameof(EditorAutomationRequest.action)],
                nameof(EditorAutomationRequest.action),
                false,
                false,
                (
                    dispatcher,
                    request,
                    _
                ) => Immediate(dispatcher.DispatchDescribe(request))
            ),
            new EditorAutomationOperationDescriptor(
                "queries",
                "Lists Editor queries, or describes one query when query is set.",
                [nameof(EditorAutomationRequest.query)],
                null,
                false,
                false,
                (
                    dispatcher,
                    request,
                    _
                ) => Immediate(dispatcher.DispatchQueries(request))
            ),
            new EditorAutomationOperationDescriptor(
                "query",
                "Captures one Editor query snapshot for optional stable target references.",
                [
                    nameof(EditorAutomationRequest.query),
                    nameof(EditorAutomationRequest.arguments),
                    nameof(EditorAutomationRequest.targets),
                    nameof(EditorAutomationRequest.offset),
                    nameof(EditorAutomationRequest.count),
                    nameof(EditorAutomationRequest.expectedGeneration)
                ],
                nameof(EditorAutomationRequest.query),
                false,
                false,
                (
                    dispatcher,
                    request,
                    _
                ) => Immediate(dispatcher.DispatchQuery(request))
            ),
            new EditorAutomationOperationDescriptor(
                "execute",
                "Executes one Editor action with stable target references and serialized arguments.",
                [.. executeProperties, nameof(EditorAutomationRequest.operationID)],
                nameof(EditorAutomationRequest.action),
                true,
                true,
                static (
                    dispatcher,
                    request,
                    cancellationToken
                ) => dispatcher.DispatchExecute(request, cancellationToken),
                batchProperties: executeProperties
            ),
            new EditorAutomationOperationDescriptor(
                "begin",
                "Begins a named continuous edit owned by this client.",
                [nameof(EditorAutomationRequest.name)],
                nameof(EditorAutomationRequest.name),
                false,
                false,
                (
                    dispatcher,
                    request,
                    _
                ) => Immediate(dispatcher.DispatchBegin(request))
            ),
            new EditorAutomationOperationDescriptor(
                "commit",
                "Commits a continuous edit as one History entry.",
                [nameof(EditorAutomationRequest.operationID)],
                nameof(EditorAutomationRequest.operationID),
                false,
                false,
                (
                    dispatcher,
                    request,
                    _
                ) => Immediate(dispatcher.DispatchCommit(request))
            ),
            new EditorAutomationOperationDescriptor(
                "cancel",
                "Cancels a continuous edit and rolls back its changes.",
                [nameof(EditorAutomationRequest.operationID)],
                nameof(EditorAutomationRequest.operationID),
                false,
                false,
                (
                    dispatcher,
                    request,
                    _
                ) => Immediate(dispatcher.DispatchCancel(request))
            ),
            new EditorAutomationOperationDescriptor(
                "operation",
                "Reads the state of a continuous edit.",
                [nameof(EditorAutomationRequest.operationID)],
                nameof(EditorAutomationRequest.operationID),
                false,
                false,
                (
                    dispatcher,
                    request,
                    _
                ) => Immediate(dispatcher.DispatchOperation(request))
            ),
            new EditorAutomationOperationDescriptor(
                "batch",
                "Runs uniquely named transactional execute steps in order as one Undo entry.",
                [nameof(EditorAutomationRequest.name), nameof(EditorAutomationRequest.steps)],
                nameof(EditorAutomationRequest.steps),
                false,
                false,
                (
                    dispatcher,
                    request,
                    cancellationToken
                ) => Immediate(dispatcher.DispatchBatch(request, cancellationToken))
            ),
            new EditorAutomationOperationDescriptor(
                "events",
                "Reads completed actions and Play Mode state changes recorded after a journal cursor; pass nextCursor to the next call.",
                [
                    nameof(EditorAutomationRequest.after),
                    nameof(EditorAutomationRequest.kinds),
                    nameof(EditorAutomationRequest.count)
                ],
                null,
                false,
                false,
                (
                    dispatcher,
                    request,
                    _
                ) => Immediate(dispatcher.DispatchEvents(request))
            ),
            new EditorAutomationOperationDescriptor(
                "result",
                "Reads the retained outcome of a request without executing it again.",
                [nameof(EditorAutomationRequest.resultRequestID)],
                nameof(EditorAutomationRequest.resultRequestID),
                false,
                false,
                null
            )
        ];

        this.all = Array.AsReadOnly(operations);

        m_byName = operations.ToDictionary(static operation => operation.name, StringComparer.Ordinal);
    }

    internal IReadOnlyList<EditorAutomationOperationDescriptor> all { get; }

    internal EditorAutomationOperationDescriptor execute => m_byName["execute"];

    internal EditorAutomationOperationDescriptor? Find(string? name)
        => name is null ? null : m_byName.GetValueOrDefault(name);

    private EditorAutomationOperationDispatchResult Immediate(EditorAutomationResponse response) => new(response, null);
}

internal delegate EditorAutomationOperationDispatchResult EditorAutomationOperationHandler(
    EditorAutomationDispatcher dispatcher,
    EditorAutomationRequest request,
    CancellationToken cancellationToken
);

internal sealed record EditorAutomationOperationDescriptor(
    string name,
    string description,
    IReadOnlyList<string> properties,
    string? required,
    bool dispatchWhenCanceled,
    bool cancelRunningOperationOnArgumentFailure,
    EditorAutomationOperationHandler? dispatch,
    IReadOnlyList<string>? batchProperties = null
);

internal readonly record struct EditorAutomationOperationDispatchResult(
    EditorAutomationResponse response,
    Task<EditorActionResult>? completion,
    EditorActionArtifact? payload = null
);

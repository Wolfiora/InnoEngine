using System;
using System.Linq;
using Inno.Core.Serialization;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorActionRouter
{
    internal void Enqueue(
        string action,
        EditorActionContext context,
        SerializationRegistry? serialization
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(context);
        using EditorInteractions.ActionInvocation invocation = interactions.EnterActionScope();
        ResolvedAction? resolved = ResolveWithSpecificity(action, context);
        if (resolved is null || resolved.Value.conflict is not null)
        {
            _ = Failure(
                action,
                context,
                EditorActionStatus.InvalidArguments,
                resolved?.conflict ?? "The queued action does not match a declaration."
            );
            return;
        }
        Type? argumentType = resolved.Value.registration.argumentType;
        if (argumentType is not null && serialization is null)
        {
            _ = Failure(
                action,
                context,
                EditorActionStatus.Unavailable,
                "The host cannot capture action arguments without serialization."
            );
            return;
        }
        try
        {
            byte[] bytes = argumentType is null ? [] : EncodeArgument(argumentType, context.argument!, serialization!);
            var request = new EditorActionRequest(
                action,
                ContractName(argumentType),
                bytes,
                area: context.area,
                expectedGeneration: catalog.extensions.generation
            );
            var pending = new PendingAction(
                request,
                new EditorTargetReference(context.target),
                context.target is not null,
                context.targets.Select(static target => new EditorTargetReference(target)).ToArray(),
                context.isPresentation
            );
            m_pending.Enqueue(pending);
        }
        catch (Exception exception)
        {
            _ = Failure(
                action,
                context,
                EditorActionStatus.InvalidArguments,
                "Action arguments could not be captured: " + exception.Message
            );
        }
    }

    internal void Flush(SerializationRegistry? serialization)
    {
        while (m_pending.TryDequeue(out PendingAction? pending))
        {
            using EditorInteractions.ActionInvocation invocation = interactions.EnterActionScope();
            EditorActionRequest request = pending.request;
            object? target = pending.target.Resolve(interactions);
            object?[] targets = pending.targets.Select(reference => reference.Resolve(interactions)).ToArray();
            var context = new EditorActionContext(editor, interactions, request.area, target);
            if (request.expectedGeneration != catalog.extensions.generation)
            {
                _ = Failure(request.action, context, EditorActionStatus.Conflict, "The queued action belongs to a retired generation.");
                continue;
            }
            if (pending.hasTarget && target is null || targets.Any(static value => value is null))
            {
                _ = Failure(request.action, context, EditorActionStatus.TargetUnavailable, "A queued target is no longer available.");
                continue;
            }
            ResolvedAction? resolved = ResolveWithSpecificity(request.action, context, request.argumentContract);
            if (resolved is null || resolved.Value.conflict is not null)
            {
                _ = Failure(request.action, context, EditorActionStatus.Conflict, "The queued declaration is no longer unambiguous.");
                continue;
            }
            object? argument = null;
            try
            {
                if (resolved.Value.registration.argumentType is Type argumentType)
                {
                    argument = DecodeArgument(
                        argumentType,
                        request.argumentBytes,
                        serialization ?? throw new InvalidOperationException("The host no longer provides argument serialization.")
                    );
                }
            }
            catch (Exception exception)
            {
                _ = Failure(
                    request.action,
                    context,
                    EditorActionStatus.InvalidArguments,
                    "Queued arguments could not be decoded: " + exception.Message
                );
                continue;
            }
            var execution = new EditorActionContext(
                editor,
                interactions,
                request.area,
                target,
                argument,
                Array.AsReadOnly(targets.Select(static value => value!).ToArray()),
                isPresentation: pending.isPresentation
            );
            _ = Execute(request.action, execution);
        }
        FlushPendingCompletions();
    }

    private sealed record PendingAction(
        EditorActionRequest request,
        EditorTargetReference target,
        bool hasTarget,
        EditorTargetReference[] targets,
        bool isPresentation
    );
}

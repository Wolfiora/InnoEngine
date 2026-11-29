using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Inno.Core.Identity;
using Inno.Core.Serialization;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorActionRouter
{
    private IReadOnlyList<EditorActionDescriptor>? m_descriptors;

    internal IReadOnlyList<EditorActionDescriptor> Describe(
        string? action,
        SerializationRegistry? serialization
    ) {
        if (action is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(action);
        }
        EditorExtensionCatalog.Snapshot snapshot = catalog.extensions;
        m_descriptors ??= Array.AsReadOnly(
            snapshot.actions.Select(registration => new EditorActionDescriptor(
                snapshot.generation,
                registration.id,
                registration.area ?? string.Empty,
                registration.attribute.priority,
                registration.type.FullName ?? registration.type.Name,
                registration.type.Assembly.GetName().Name ?? string.Empty,
                ContractName(registration.targetType),
                ContractName(registration.argumentType),
                EditorValueCodec.Describe(registration.argumentType, serialization),
                registration.attribute.transactional
            )).ToArray()
        );
        return action is null
               ? m_descriptors
               : Array.AsReadOnly(m_descriptors.Where(value => string.Equals(value.action, action, StringComparison.Ordinal)).ToArray());
    }

    internal EditorActionRequest CreateRequest(
        EditorActionRequest request,
        object argument,
        SerializationRegistry serialization
    ) {
        EditorActionResult? targetFailure = ResolveTargets(request, out IReadOnlyList<object> targets);
        if (targetFailure is not null)
        {
            throw new ArgumentException(targetFailure.message, nameof(request));
        }
        var context = new EditorActionContext(editor, interactions, request.area, targets.FirstOrDefault(), argument, targets);
        ResolvedAction? resolved = ResolveWithSpecificity(request.action, context);
        if (resolved is null || resolved.Value.conflict is not null || resolved.Value.registration.argumentType is not Type argumentType)
        {
            throw new ArgumentException(
                resolved?.conflict ?? "No unambiguous action declaration accepts the supplied target and argument.",
                nameof(request)
            );
        }
        Guid generation = catalog.extensions.generation;
        byte[] bytes = EncodeArgument(argumentType, argument, serialization);
        return new EditorActionRequest(request.action, ContractName(argumentType), bytes, request.targets, request.area, generation);
    }

    internal EditorActionResult? PrepareRequest(
        EditorActionRequest request,
        SerializationRegistry? serialization,
        out EditorActionContext? context,
        CancellationToken cancellationToken
    ) {
        context = null;
        if (request.expectedGeneration != Guid.Empty && request.expectedGeneration != catalog.extensions.generation)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The action catalog changed after this request was prepared.");
        }
        EditorActionResult? targetFailure = ResolveTargets(request, out IReadOnlyList<object> targets);
        if (targetFailure is not null)
        {
            return targetFailure;
        }
        var candidate = new EditorActionContext(editor, interactions, request.area, targets.FirstOrDefault(), targets: targets);
        ResolvedAction? resolved = ResolveWithSpecificity(request.action, candidate, request.argumentContract);
        if (resolved is null)
        {
            return EditorActionResult.Failure(
                index.ContainsKey(request.action) ? EditorActionStatus.InvalidArguments : EditorActionStatus.NotFound,
                $"No action declaration matches '{request.action}', its targets, area and argument contract."
            );
        }
        if (resolved.Value.conflict is string conflict)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, conflict);
        }
        object? argument = null;
        if (resolved.Value.registration.argumentType is Type argumentType)
        {
            if (serialization is null)
            {
                return EditorActionResult.Failure(
                    EditorActionStatus.Unavailable,
                    "This Editor host has no argument serialization service."
                );
            }
            try
            {
                byte[]? structured = request.argumentJson is string json
                                     ? EncodeArgument(
                                         argumentType,
                                         EditorValueCodec.ReadJson(json, argumentType, serialization)
                                         ?? throw new ArgumentException("The root action argument cannot be null."),
                                         serialization
                                     )
                                     : null;
                argument = DecodeArgument(argumentType, structured is null ? request.argumentBytes : structured, serialization);
                if (argument is null || !argumentType.IsInstanceOfType(argument))
                {
                    return EditorActionResult.Failure(
                        EditorActionStatus.InvalidArguments,
                        "The decoded argument does not satisfy its declaration."
                    );
                }
            }
            catch (OperationCanceledException)
            {
                return EditorActionResult.Failure(EditorActionStatus.Canceled, "The action argument capture was canceled.");
            }
            catch (Exception exception)
            {
                return EditorActionResult.Failure(
                    EditorActionStatus.InvalidArguments,
                    $"The action argument could not be decoded: {exception.Message}"
                );
            }
        }
        context = new EditorActionContext(
            editor,
            interactions,
            request.area,
            targets.FirstOrDefault(),
            argument,
            targets,
            cancellationToken: cancellationToken
        );
        return null;
    }

    internal EditorActionAvailability CheckAvailability(
        string action,
        EditorActionContext context
    ) {
        ResolvedAction? resolved = ResolveWithSpecificity(action, context);
        if (resolved is null)
        {
            return new EditorActionAvailability(EditorActionStatus.NotFound, "The action declaration is unavailable.");
        }
        if (resolved.Value.conflict is string conflict)
        {
            return new EditorActionAvailability(EditorActionStatus.Conflict, conflict);
        }
        if (interactions.CheckClientEditAdmission(resolved.Value.registration.attribute) is EditorActionResult rejected)
        {
            return new EditorActionAvailability(rejected.status, rejected.message);
        }
        try
        {
            EditorActionState state = resolved.Value.registration.action.QueryInternal(context);
            return state.isEnabled
                   ? new EditorActionAvailability(EditorActionStatus.Succeeded, string.Empty)
                   : new EditorActionAvailability(
                       EditorActionStatus.Unavailable,
                       state.unavailableReason ?? "The action is currently unavailable."
                   );
        }
        catch (Exception exception)
        {
            return new EditorActionAvailability(EditorActionStatus.Failed, $"The action query failed: {exception.Message}");
        }
    }

    private EditorActionResult? ResolveTargets(
        EditorActionRequest request,
        out IReadOnlyList<object> targets
    ) {
        var resolved = new object[request.targets.Count];
        targets = Array.AsReadOnly(resolved);
        for (int index = 0; index < request.targets.Count; index++)
        {
            EditorObjectReference reference = request.targets[index];
            if (!interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
                || target is null || target.identity.persistentID != reference.persistentID
            ) {
                return EditorActionResult.Failure(
                    EditorActionStatus.TargetUnavailable,
                    "An explicit target is no longer owned by this Editor session."
                );
            }
            resolved[index] = target;
        }
        return null;
    }

    private static string ContractName(Type? type)
        => type is null ? string.Empty : $"{type.Assembly.GetName().Name}/{type.FullName ?? type.Name}";
}

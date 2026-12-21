using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Execution;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorInteractions
{
    /// <inheritdoc/>
    public IReadOnlyList<EditorQueryDescriptor> DescribeQueries(string? query = null)
    {
        EnsureActionOwner();
        if (query is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(query);
        }
        using ActionInvocation invocation = EnterActionScope();
        if (m_catalog is null)
        {
            return [];
        }
        EditorExtensionCatalog.Snapshot snapshot = m_catalog.extensions;
        return Array.AsReadOnly(
            snapshot.queries
                .Where(value => query is null || string.Equals(value.id, query, StringComparison.Ordinal))
                .Select(value => new EditorQueryDescriptor(
                    snapshot.generation,
                    value.id,
                    value.type.FullName ?? value.type.Name,
                    value.type.Assembly.GetName().Name ?? string.Empty,
                    EditorActionRouter.ContractName(value.query.argumentType),
                    m_editorValueCodec.Describe(value.query.argumentType, m_actionSerialization),
                    EditorActionRouter.ContractName(value.query.resultType),
                    value.description
                ))
                .ToArray()
        );
    }

    /// <inheritdoc/>
    public EditorQueryResult CaptureQuery(EditorQueryRequest request)
    {
        EnsureActionOwner();
        ArgumentNullException.ThrowIfNull(request);
        using ActionInvocation invocation = EnterActionScope();
        if (request.expectedGeneration is { } expected && expected != m_catalog?.extensions.generation)
        {
            return EditorQueryResult.Failure(EditorActionStatus.Conflict, "The query catalog has changed.");
        }
        EditorExtensionCatalog.QueryRegistration? registration = m_catalog?.extensions.queries
            .FirstOrDefault(value => string.Equals(value.id, request.query, StringComparison.Ordinal));
        if (registration is null)
        {
            return EditorQueryResult.Failure(EditorActionStatus.NotFound, $"Editor query '{request.query}' is not declared.");
        }
        object? argument = null;
        if (registration.query.argumentType is Type argumentType)
        {
            if (request.argumentJson is null || m_actionSerialization is null)
            {
                return EditorQueryResult.Failure(
                    EditorActionStatus.InvalidArguments,
                    $"Editor query '{request.query}' requires an argument."
                );
            }
            try
            {
                argument = m_editorValueCodec.ReadJson(request.argumentJson, argumentType, m_actionSerialization);
            }
            catch (Exception exception) when (
                exception is ArgumentException
                or FormatException
                or InvalidOperationException
                or System.Text.Json.JsonException
            )
            {
                return EditorQueryResult.Failure(EditorActionStatus.InvalidArguments, exception.Message);
            }
        }
        else if (request.argumentJson is not null)
        {
            return EditorQueryResult.Failure(EditorActionStatus.InvalidArguments, $"Editor query '{request.query}' takes no argument.");
        }
        try
        {
            object? value = registration.query.CaptureInternal(
                new EditorQueryContext(request.targets, request.offset, request.count),
                argument
            );
            return value as EditorQueryResult ?? EditorQueryResult.Success(value, registration.query.resultType);
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is not null)
        {
            throw;
        }
        catch (ArgumentException exception)
        {
            return EditorQueryResult.Failure(EditorActionStatus.InvalidArguments, exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return EditorQueryResult.Failure(EditorActionStatus.Unavailable, exception.Message);
        }
    }
}

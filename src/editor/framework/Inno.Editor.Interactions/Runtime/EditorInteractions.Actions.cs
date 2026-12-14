using System;
using System.Collections.Generic;
using System.Threading;
using Inno.Core.Serialization;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorInteractions
{
    private readonly SerializationRegistry? m_actionSerialization;
    private readonly Func<IDisposable>? m_enterExecution;
    private int m_actionInvocations;

    /// <inheritdoc/>
    public IReadOnlyList<EditorActionDescriptor> Describe(string? action = null)
    {
        EnsureActionOwner();
        using ActionInvocation invocation = EnterActionScope();
        return actions.Describe(action, m_actionSerialization);
    }

    /// <inheritdoc/>
    public EditorActionRequest CreateRequest(
        string action,
        object argument,
        IReadOnlyList<EditorObjectReference>? targets = null,
        string area = "editor/global"
    ) {
        EnsureActionOwner();
        ArgumentNullException.ThrowIfNull(argument);
        using ActionInvocation invocation = EnterActionScope();
        SerializationRegistry serialization = m_actionSerialization ?? throw new InvalidOperationException(
            "This Editor host has no argument serialization service."
        );
        return actions.CreateRequest(new EditorActionRequest(action, targets, area), argument, serialization);
    }

    /// <inheritdoc/>
    public EditorActionAvailability Query(EditorActionRequest request)
    {
        EnsureActionOwner();
        ArgumentNullException.ThrowIfNull(request);
        using ActionInvocation invocation = EnterActionScope();
        EditorActionResult? rejection = actions.PrepareRequest(request, m_actionSerialization, out EditorActionContext? context, default);
        return rejection is not null
               ? new EditorActionAvailability(rejection.status, rejection.message)
               : actions.CheckAvailability(request.action, context!);
    }

    /// <inheritdoc/>
    public EditorActionResult Execute(
        EditorActionRequest request,
        CancellationToken cancellationToken = default
    ) {
        EnsureActionOwner();
        ArgumentNullException.ThrowIfNull(request);
        using ActionInvocation invocation = EnterActionScope();
        if (cancellationToken.IsCancellationRequested)
        {
            return EditorActionResult.Failure(EditorActionStatus.Canceled, "The request was canceled before execution.");
        }
        EditorActionResult? rejection = actions.PrepareRequest(
            request,
            m_actionSerialization,
            out EditorActionContext? context,
            cancellationToken
        );
        return rejection ?? actions.Execute(request.action, context!);
    }

    internal ActionInvocation EnterActionScope()
    {
        EnsureActionOwner();
        IDisposable? execution = null;
        if (m_actionInvocations == 0)
        {
            execution = m_enterExecution?.Invoke();
            try
            {
                _ = m_catalog?.extensions ?? throw new InvalidOperationException("The Editor action catalog is not attached.");
            }
            catch
            {
                execution?.Dispose();
                throw;
            }
        }
        m_actionInvocations++;
        return new ActionInvocation(this, execution);
    }

    private void EnsureActionOwner()
    {
        EnsureOwnerThread();
        ObjectDisposedException.ThrowIf(m_identityDomainsRetired, this);
        if (m_generationTransitionPrepared)
        {
            throw new InvalidOperationException("Actions are unavailable during an extension generation transition.");
        }
    }

    internal readonly struct ActionInvocation(
        EditorInteractions owner,
        IDisposable? execution
    ) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            owner.m_actionInvocations--;
            execution?.Dispose();
        }
    }
}

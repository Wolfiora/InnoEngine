using System;
using System.Collections.Generic;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Runtime.Contracts;

namespace Inno.Input.Runtime;

/// <summary>
/// Owns the input connections for an application. Each route has an independent capture cursor and text focus.
/// </summary>
[HostModule("inno.host.input", order = -1000)]
public sealed class InputHostModule : HostModule
{
    private readonly Dictionary<InputModule, IInputBackend> m_routes = [];

    /// <inheritdoc/>
    protected override void OnStop(RuntimeContext context)
    {
        List<Exception> failures = [];
        foreach (InputModule session in new List<InputModule>(m_routes.Keys))
        {
            try
            {
                Disconnect(session);
            }
            catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
            {
                failures.Add(failure);
            }
        }
        if (failures.Count != 0) throw new AggregateException("Input route retirement failed.", failures);
    }

    internal void Connect(
        InputRoute route,
        InputModule session
    ) {
        IInputBackend connection = route.open();
        foreach (IInputBackend existing in m_routes.Values)
        {
            if (ReferenceEquals(existing, connection))
            {
                throw new InvalidOperationException("An input connection cannot be shared between sessions.");
            }
        }
        m_routes.Add(session, connection);
        connection.AttachDevices(session);
    }

    internal InputSnapshot Capture(
        InputModule session,
        long frameIndex
    ) => m_routes[session].Capture(frameIndex);

    internal void SetTextInput(
        InputModule session,
        TextInputRequest? request
    ) => m_routes[session].SetTextInput(request);

    internal void Disconnect(InputModule session)
    {
        if (!m_routes.TryGetValue(session, out IInputBackend? connection)) return;
        try
        {
            connection.Dispose();
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
        {
            m_routes.Remove(session);
            throw;
        }
        m_routes.Remove(session);
    }
}

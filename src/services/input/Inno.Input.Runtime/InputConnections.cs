using System;
using System.Collections.Generic;
using Inno.Core.Execution;

namespace Inno.Input.Runtime;

internal sealed class InputConnections
{
    private readonly HashSet<IInputBackend> m_active = new(ReferenceEqualityComparer.Instance);

    internal IInputBackend Open(InputRoute route)
    {
        IInputBackend connection = route.open();
        if (!m_active.Add(connection))
        {
            throw new InvalidOperationException("An input connection cannot be shared between sessions.");
        }
        return connection;
    }

    internal void Disconnect(IInputBackend connection)
    {
        if (!m_active.Contains(connection)) return;
        try
        {
            connection.Dispose();
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
        {
            m_active.Remove(connection);
            throw;
        }
        m_active.Remove(connection);
    }

    internal void Close()
    {
        List<Exception> failures = [];
        foreach (IInputBackend connection in new List<IInputBackend>(m_active))
        {
            try
            {
                Disconnect(connection);
            }
            catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
            {
                failures.Add(failure);
            }
        }
        if (failures.Count != 0) throw new AggregateException("Input route retirement failed.", failures);
    }
}

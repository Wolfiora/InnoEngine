using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;

namespace Inno.Editor.Automation.Tests;

internal sealed class AutomationClientRetirementProbe
{
    private readonly Lock m_gate = new();
    private readonly Dictionary<Guid, int> m_pendingAttempts = [];
    private readonly HashSet<Guid> m_held = [];
    private readonly HashSet<Guid> m_retired = [];
    private Guid m_lastHeld;

    internal Guid lastHeld
    {
        get
        {
            lock (m_gate)
            {
                return m_lastHeld;
            }
        }
    }

    internal void Hold(Guid client)
    {
        lock (m_gate)
        {
            m_held.Add(client);
            m_pendingAttempts[client] = 0;
            m_lastHeld = client;
        }
    }

    internal void Release(Guid client)
    {
        lock (m_gate)
        {
            m_held.Remove(client);
        }
    }

    internal void Retire(Guid client)
    {
        lock (m_gate)
        {
            if (m_held.Contains(client))
            {
                m_pendingAttempts[client]++;
                throw new RetirementPendingException("The probe still owns work for the retiring action client.");
            }
            if (m_pendingAttempts.ContainsKey(client))
            {
                m_retired.Add(client);
            }
        }
    }

    internal async Task WaitForPendingAttemptsAsync(
        Guid client,
        int attempts,
        CancellationToken cancellationToken
    ) {
        while (true)
        {
            lock (m_gate)
            {
                if (m_pendingAttempts[client] >= attempts)
                {
                    return;
                }
            }
            await Task.Delay(5, cancellationToken);
        }
    }

    internal async Task WaitForRetiredAsync(
        Guid client,
        CancellationToken cancellationToken
    ) {
        while (!IsRetired(client))
        {
            await Task.Delay(5, cancellationToken);
        }
    }

    internal bool IsRetired(Guid client)
    {
        lock (m_gate)
        {
            return m_retired.Contains(client);
        }
    }
}

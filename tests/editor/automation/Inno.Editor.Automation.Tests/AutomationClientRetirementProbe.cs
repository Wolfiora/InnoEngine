using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

internal sealed class AutomationClientRetirementProbe
{
    private static readonly Lock GATE = new();
    private static readonly Dictionary<Guid, int> PENDING_ATTEMPTS = [];
    private static readonly HashSet<Guid> HELD = [];
    private static readonly HashSet<Guid> RETIRED = [];
    private static Guid s_lastHeld;

    private AutomationClientRetirementProbe() {}

    internal static Guid lastHeld
    {
        get
        {
            lock (GATE)
            {
                return s_lastHeld;
            }
        }
    }

    internal static void Hold(Guid client)
    {
        lock (GATE)
        {
            HELD.Add(client);
            PENDING_ATTEMPTS[client] = 0;
            s_lastHeld = client;
        }
    }

    internal static void Release(Guid client)
    {
        lock (GATE)
        {
            HELD.Remove(client);
        }
    }

    internal static void Retire(Guid client)
    {
        lock (GATE)
        {
            if (HELD.Contains(client))
            {
                PENDING_ATTEMPTS[client]++;
                throw new RetirementPendingException("The probe still owns work for the retiring action client.");
            }
            if (PENDING_ATTEMPTS.ContainsKey(client))
            {
                RETIRED.Add(client);
            }
        }
    }

    internal static async Task WaitForPendingAttemptsAsync(
        Guid client,
        int attempts,
        CancellationToken cancellationToken
    ) {
        while (true)
        {
            lock (GATE)
            {
                if (PENDING_ATTEMPTS[client] >= attempts)
                {
                    return;
                }
            }
            await Task.Delay(5, cancellationToken);
        }
    }

    internal static bool IsRetired(Guid client)
    {
        lock (GATE)
        {
            return RETIRED.Contains(client);
        }
    }

    internal static async Task WaitForRetiredAsync(
        Guid client,
        CancellationToken cancellationToken
    ) {
        while (!IsRetired(client))
        {
            await Task.Delay(5, cancellationToken);
        }
    }
}

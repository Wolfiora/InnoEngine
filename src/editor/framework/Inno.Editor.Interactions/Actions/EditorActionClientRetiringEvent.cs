using System;
using Inno.Core.Events;

namespace Inno.Editor.Interactions;

/// <summary>
/// Requests synchronous retirement of a client's feature-owned activities on the workspace owner thread.
/// </summary>
/// <remarks>
/// Published after unfinished history rolls back and before the client is forgotten. Feature owners must
/// release their activities, must not consume this notification, and may report pending retirement to
/// retain ownership for a retry. Handlers must be idempotent because retries repeat the notification.
/// </remarks>
public sealed class EditorActionClientRetiringEvent : Event
{
    internal EditorActionClientRetiringEvent(Guid clientID)
    {
        this.clientID = clientID;
    }

    /// <summary>
    /// Gets the retiring client identity within this workspace.
    /// </summary>
    public Guid clientID { get; }
}

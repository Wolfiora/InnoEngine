using System;
using System.Collections.Generic;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Input;

namespace Inno.Adapter.Input;

/// <summary>
/// Routes backend-neutral platform events into isolated runtime input backends.
/// </summary>
public interface IInputEventSource : IDisposable
{
    /// <summary>
    /// Gets a copied connection snapshot for initializing a newly owned viewport source without replaying held controls.
    /// </summary>
    IReadOnlyList<Guid> connectedGamepads { get; }

    /// <summary>
    /// Gets the current session's text-entry request for host focus arbitration, or null.
    /// Conflicting requests from multiple sessions fail explicitly instead of choosing by iteration order.
    /// </summary>
    TextInputRequest? textInputRequest { get; }

    /// <summary>
    /// Creates an isolated input backend owned by one runtime session.
    /// </summary>
    /// <returns>
    /// A caller-owned input backend connected to this event source.
    /// </returns>
    IInputBackend CreateBackend();

    /// <summary>
    /// Routes one backend-neutral platform event to active input backends.
    /// </summary>
    /// <param name="evnt">
    /// Event produced by the active platform application.
    /// </param>
    void ProcessEvent(Event evnt);
}

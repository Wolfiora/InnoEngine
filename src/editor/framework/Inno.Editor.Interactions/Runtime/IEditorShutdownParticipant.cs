using System;
using Inno.Core.Execution;

namespace Inno.Editor.Interactions;

/// <summary>
/// Advances host-owned retirement after action-client shutdown reports pending work.
/// </summary>
/// <remarks>
/// The runtime invokes participants on its owner thread after a retryable action-client retirement barrier and before
/// extension-catalog shutdown. Implementations advance only their own resources without running editor updates.
/// </remarks>
public interface IEditorShutdownParticipant
{
    /// <summary>
    /// Advances this service's owner-thread retirement while preserving the initiating barrier.
    /// </summary>
    /// <param name="pendingRetirement">
    /// The retryable action-client retirement failure.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The pending retirement is null.
    /// </exception>
    /// <exception cref="RetirementPendingException">
    /// Owned work remains pending or could not be advanced.
    /// </exception>
    void OnRetirementPending(Exception pendingRetirement);
}

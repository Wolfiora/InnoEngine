using System;
using Inno.Core.Input;

namespace Inno.Input;

/// <summary>
/// Captures complete input state from one platform backend at frame boundaries.
/// </summary>
public interface IInputBackend : IDisposable
{
    /// <summary>
    /// Publishes or cancels the owning session's text request. The host applies it at its platform
    /// boundary; this method must not create windows or synchronously invoke platform input APIs.
    /// Unsupported backends reject non-null requests with NotSupportedException.
    /// </summary>
    /// <param name="request">
    /// The current control identity and caret, or null to cancel the request.
    /// </param>
    void SetTextInput(TextInputRequest? request);

    /// <summary>
    /// Binds platform devices to the owning input session before its first frame.
    /// The backend borrows the source and retires its connections when disposed.
    /// </summary>
    /// <param name="source">
    /// The session's authoritative device owner. Bind exactly once on its owner thread.
    /// </param>
    void AttachDevices(IInputDeviceSource source);

    /// <summary>
    /// Captures a snapshot and consumes transient press, release, movement, and wheel state.
    /// </summary>
    /// <param name="frameIndex">
    /// The runtime frame receiving the snapshot.
    /// </param>
    /// <returns>
    /// The immutable state for that exact frame.
    /// </returns>
    InputSnapshot Capture(long frameIndex);
}

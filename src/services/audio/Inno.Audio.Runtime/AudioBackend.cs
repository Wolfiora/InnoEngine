using System;
using Inno.Core.Diagnostics;
using Inno.Runtime.Contracts;

namespace Inno.Audio.Runtime;

/// <summary>
/// Supplies device acquisition, settings and session-scoped audio integration.
/// </summary>
/// <param name="createDevice">
/// Acquires the initial device with a session reporter.
/// </param>
/// <param name="recover">
/// Creates a replacement after device loss.
/// </param>
/// <param name="options">
/// Playback and decoding limits.
/// </param>
/// <param name="configure">
/// Applies session mixer settings and registers the started owner.
/// </param>
/// <param name="reporter">
/// Optional host-owned diagnostic destination.
/// </param>
public sealed record AudioBackend(
    Func<IDiagnosticReporter, IAudioDevice> createDevice,
    Func<IAudioDevice>? recover = null,
    AudioRuntimeOptions? options = null,
    Action<AudioRuntime, RuntimeContext>? configure = null,
    IDiagnosticReporter? reporter = null
);

using System;
using Inno.Core.Diagnostics;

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
/// <param name="settings">
/// Initial mixer and master volume, when supplied by the project.
/// </param>
/// <param name="register">
/// Registers the active session and returns a token released when playback stops.
/// </param>
/// <param name="reporter">
/// Optional host-owned diagnostic destination.
/// </param>
public sealed record AudioBackend(
    Func<IDiagnosticReporter, IAudioDevice> createDevice,
    Func<IAudioDevice>? recover = null,
    AudioRuntimeOptions? options = null,
    AudioProjectSettings? settings = null,
    Func<IDisposable>? register = null,
    IDiagnosticReporter? reporter = null
);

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
/// Explicit playback and decoding limits. When omitted, the session uses its project settings.
/// </param>
/// <param name="settings">
/// Initial mixer, master volume and default playback limits supplied by the project.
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
) {
    internal AudioRuntimeOptions CreateOptions()
    {
        if (options is not null) return options.Validate();
        if (settings is null) return new AudioRuntimeOptions();
        return new AudioRuntimeOptions
        {
            maxVoices = settings.maxVoices,
            decodedCacheBudgetBytes = settings.decodedCacheBudgetBytes,
            automaticStreamingThresholdBytes = settings.automaticStreamingThresholdBytes
        }.Validate();
    }
}

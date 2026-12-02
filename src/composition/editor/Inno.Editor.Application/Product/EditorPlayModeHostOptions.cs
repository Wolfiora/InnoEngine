using System;
using System.Collections.Generic;
using Inno.Audio;
using Inno.Editor.PlayMode;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Editor.Application;

/// <summary>
/// Selects the product services of Play Mode in an editor that does not create a presentation surface.
/// </summary>
/// <remarks>
/// The host composes the Play runtime session, its audio host and its frame loop from these factories. The product keeps
/// ownership of any input source captured by <see cref="createSubsystems"/> and must outlive the host.
/// </remarks>
public sealed class EditorPlayModeHostOptions
{
    /// <summary>
    /// Gets the shared owner for virtual input focus and rendered viewport generations.
    /// </summary>
    public required EditorViewportInputs inputs { get; init; }

    /// <summary>
    /// Gets the factory of the audio device shared by Play sessions, such as a muted device for unattended hosts.
    /// </summary>
    public required Func<IAudioDevice> createAudioDevice { get; init; }

    /// <summary>
    /// Gets whether Play may start with muted audio when its device factory fails.
    /// </summary>
    public bool allowMutedDeviceFallback { get; init; } = true;

    /// <summary>
    /// Gets the product subsystems of one Play session from the session and the host-owned audio binding,
    /// which the result must contain exactly once.
    /// </summary>
    public required Func<RuntimeSession, RuntimeSubsystemBinding, IReadOnlyList<RuntimeSubsystemBinding>> createSubsystems { get; init; }
}

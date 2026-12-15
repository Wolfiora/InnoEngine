using System;
using System.Collections.Generic;
using Inno.Animation.Runtime;
using Inno.Audio;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

/// <summary>
/// Provides explicit default product composition, independent of Editor and Player loop implementations.
/// </summary>
public sealed class DefaultEngine
{
    private readonly InputSubsystem m_input = new();
    private readonly StorageSubsystem m_storage = new();
    private readonly TextSubsystem m_text = new();
    private readonly UISubsystem m_ui = new();
    private readonly AudioSubsystem m_audio = new();
    private readonly RenderingSubsystem m_rendering = new();

    /// <summary>
    /// Creates the complete default session bindings from local subsystem declarations.
    /// </summary>
    /// <param name="context">
    /// The strongly typed composition inputs borrowed during composition.
    /// </param>
    /// <returns>
    /// The bindings whose instances the receiving session owns.
    /// </returns>
    public IReadOnlyList<RuntimeModuleRegistration> CreateSessionModules(EngineSessionComposition context)
        => [
            m_input.Create(context),
            m_storage.Create(context),
            m_text.Create(context),
            m_ui.Create(context),
            AnimationRuntime.CreateBinding(),
            m_audio.Create(context)
        ];

    /// <summary>
    /// Creates the default host bindings over the product-configured rendering runtime.
    /// </summary>
    /// <param name="context">
    /// The rendering runtime whose domain resources are owned by this host.
    /// </param>
    /// <returns>
    /// The bindings owned by the host pipeline.
    /// </returns>
    public IReadOnlyList<RuntimeModuleRegistration> CreateHostSubsystems(RenderRuntime context)
        => [m_rendering.Create(context)];

    /// <summary>
    /// Creates only the audio binding for a session backed by deployed content.
    /// </summary>
    /// <param name="session">
    /// The receiving runtime session and its deployed asset database.
    /// </param>
    /// <param name="createDevice">
    /// The product factory for audio devices owned by this session.
    /// </param>
    /// <param name="audioSettings">
    /// The effective audio settings captured during composition.
    /// </param>
    /// <returns>
    /// The binding owned by the receiving session's subsystem pipeline.
    /// </returns>
    public static RuntimeModuleRegistration CreateDeployedAudioSubsystem(
        RuntimeSession session,
        Func<IAudioDevice> createDevice,
        Func<AudioProjectSettings> audioSettings
    ) => AudioSubsystem.CreateBinding(session, session.assets, createDevice, audioSettings);
}

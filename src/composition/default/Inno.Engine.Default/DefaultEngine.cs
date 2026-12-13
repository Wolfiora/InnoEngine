using System.Collections.Generic;
using Inno.Rendering.Runtime;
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
    private readonly AnimationSubsystem m_animation = new();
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
    public IReadOnlyList<RuntimeSubsystemBinding> CreateSessionSubsystems(EngineSessionComposition context)
        => [
            m_input.Create(context),
            m_storage.Create(context),
            m_text.Create(context),
            m_ui.Create(context),
            m_animation.Create(context),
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
    public IReadOnlyList<RuntimeSubsystemBinding> CreateHostSubsystems(RenderRuntime context)
        => [m_rendering.Create(context)];
}

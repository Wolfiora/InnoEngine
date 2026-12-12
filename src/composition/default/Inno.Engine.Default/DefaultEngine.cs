using System.Collections.Generic;
using Inno.Animation.Runtime;
using Inno.Rendering.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

/// <summary>
/// Provides explicit default product composition, independent of Editor and Player loop implementations.
/// </summary>
public static class DefaultEngine
{
    /// <summary>
    /// Creates the complete default session bindings from local subsystem declarations.
    /// </summary>
    /// <param name="context">
    /// The strongly typed composition inputs borrowed during composition.
    /// </param>
    /// <returns>
    /// The bindings whose instances the receiving session owns.
    /// </returns>
    public static IReadOnlyList<RuntimeSubsystemBinding> CreateSessionSubsystems(EngineSessionComposition context)
        => [
            InputSubsystem.Create(context),
            StorageSubsystem.Create(context),
            TextSubsystem.Create(context),
            UISubsystem.Create(context),
            AnimationRuntime.CreateBinding(),
            AudioSubsystem.Create(context)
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
    public static IReadOnlyList<RuntimeSubsystemBinding> CreateHostSubsystems(RenderRuntime context)
        => [RenderingSubsystem.Create(context)];
}

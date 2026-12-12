using System;
using System.Linq;
using Inno.Animation.Runtime;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

/// <summary>
/// Binds session-owned playback to the default Scene property protocol and discovered animation providers.
/// </summary>
public static class AnimationSubsystem
{
    internal static RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => Create(context.session, context.serialization);

    /// <summary>
    /// Creates the animation binding used by the default product and isolated execution hosts.
    /// </summary>
    /// <param name="session">
    /// The scene and asset reference owner that will receive the subsystem.
    /// </param>
    /// <param name="serialization">
    /// The receiving host's serialization registry.
    /// </param>
    /// <returns>
    /// A binding whose resources retire with the receiving session.
    /// </returns>
    public static RuntimeSubsystemBinding Create(
        RuntimeSession session,
        SerializationRegistry serialization
    ) {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(serialization);
        return RuntimeSubsystemBinding.For(owner =>
        {
            if (owner.identities != session.identities)
            {
                throw new InvalidOperationException("Animation composition must be bound to its own session.");
            }
            IAssetReferenceResolver? assets = session.options.contentStore is null
                                              ? session.options.referenceResolvers.OfType<IAssetReferenceResolver>().SingleOrDefault()
                                              : session.assets;
            var sceneBindings = new SceneAnimationBindings(owner.identities.domainID, owner.types, serialization, assets);
            return AnimationRuntime.Create(owner, sceneBindings.TryApply);
        });
    }
}

using System;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Runtime;
using Inno.Scene;

namespace Inno.Editor.Animation;

public sealed partial class AnimationDocuments
{
    internal (AnimationAsset? controller, bool enabled) ReadLegacyController(MissingGameComponent target)
    {
        var data = new LegacyControllerReference();
        _ = m_serialization.RestorePropertiesData(
            data,
            target.CaptureSerializedState(),
            SerializationPropertyRestoreMode.Strict,
            AssetSerializationContext.Create(m_assets)
        );
        return (data.controller, data.enabled);
    }

    internal AnimationPlaybackHandle? StartLegacyPlayback(
        GameObject owner,
        AnimationAsset controller
    ) {
        if (GetPlaySession() is not { } session || owner.identity.runtimeIdentity?.domainID != session.identities.domainID)
        {
            return null;
        }
        if (FindPlayer(owner, controller.identity.persistentID) is { } existing)
        {
            return existing.handle;
        }
        if (!session.subsystems.TryGetSubsystem(out AnimationRuntime? runtime) || runtime is null)
        {
            throw new InvalidOperationException("The active Play session has no animation service.");
        }
        return runtime.Play(controller, new AnimationTarget(owner.identity));
    }

    private sealed class LegacyControllerReference : ISerializable
    {
        [SerializableProperty]
        internal bool enabled { get; set; } = true;

        [SerializableProperty]
        internal AnimationAsset? controller { get; set; }
    }
}

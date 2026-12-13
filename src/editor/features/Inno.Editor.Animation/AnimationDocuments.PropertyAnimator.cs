using System;
using Inno.Animation;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Scene;

namespace Inno.Editor.Animation;

public sealed partial class AnimationDocuments
{
    internal (AnimationAsset? controller, bool enabled) ReadPropertyAnimator(MissingGameComponent target)
    {
        var data = new PropertyAnimatorState();
        _ = m_serialization.RestorePropertiesData(
            data,
            target.CaptureSerializedState(),
            SerializationPropertyRestoreMode.Strict,
            m_assetSerializationContext.Create(m_assets)
        );
        return (data.controller, data.enabled);
    }

    internal Guid? StartRecoveredPlayback(
        GameObject owner,
        AnimationAsset controller
    ) => StartPlayback(owner, controller.identity.persistentID)?.playbackID;

    private sealed class PropertyAnimatorState : ISerializable
    {
        [SerializableProperty]
        internal bool enabled { get; set; } = true;

        [SerializableProperty]
        internal AnimationAsset? controller { get; set; }
    }
}

using System;
using System.Linq;
using Avalonia.Controls;
using Inno.Animation;
using Inno.Runtime;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private static readonly (string label, TransformTrack[] tracks)[] TRANSFORM_TRACKS =
    [
        ("Local Position",
        [
            new TransformTrack(TransformAnimationBindings.POSITION, "XYZ", new AnimationValue(AnimationValueKind.Vector3, 0f)),
            new TransformTrack(TransformAnimationBindings.POSITION_X, "X", default),
            new TransformTrack(TransformAnimationBindings.POSITION_Y, "Y", default),
            new TransformTrack(TransformAnimationBindings.POSITION_Z, "Z", default)
        ]),
        ("Local Rotation",
        [
            new TransformTrack(
                TransformAnimationBindings.ROTATION,
                "Quaternion",
                new AnimationValue(AnimationValueKind.Quaternion, 0f, w: 1f)
            ),
            new TransformTrack(TransformAnimationBindings.ROTATION_X, "X (°)", default),
            new TransformTrack(TransformAnimationBindings.ROTATION_Y, "Y (°)", default),
            new TransformTrack(TransformAnimationBindings.ROTATION_Z, "Z (°)", default)
        ]),
        ("Local Scale",
        [
            new TransformTrack(TransformAnimationBindings.SCALE, "XYZ", new AnimationValue(AnimationValueKind.Vector3, 1f, 1f, 1f)),
            new TransformTrack(TransformAnimationBindings.SCALE_X, "X", new AnimationValue(AnimationValueKind.Scalar, 1f)),
            new TransformTrack(TransformAnimationBindings.SCALE_Y, "Y", new AnimationValue(AnimationValueKind.Scalar, 1f)),
            new TransformTrack(TransformAnimationBindings.SCALE_Z, "Z", new AnimationValue(AnimationValueKind.Scalar, 1f))
        ])
    ];

    private MenuItem TransformTrackMenu(
        AnimationAsset asset,
        AnimationMotion motion,
        bool canEdit
    ) {
        var menu = new MenuItem { Header = "Add Transform Track", IsEnabled = canEdit };
        foreach ((string label, TransformTrack[] tracks) in TRANSFORM_TRACKS)
        {
            var group = new MenuItem { Header = label };
            bool hasWholeTrack = HasTrack(tracks[0]);
            bool hasAxis = tracks.Skip(1).Any(HasTrack);
            foreach (TransformTrack track in tracks)
            {
                bool available = track.value.kind == AnimationValueKind.Scalar ? !hasWholeTrack : !hasAxis;
                MenuItem item = AnimationMenuItem(
                    track.label,
                    () => AddNumericTrack(asset, motion, track.binding, track.value),
                    available && !HasTrack(track)
                );
                group.Items.Add(item);
            }
            menu.Items.Add(group);
        }
        return menu;

        bool HasTrack(TransformTrack track)
            => motion.tracks.Any(item => item.bindingId == track.binding)
               || motion.extensionTracks.Any(item => item.bindingId == track.binding);
    }

    private static string NumericBindingLabel(string binding)
    {
        foreach ((string label, TransformTrack[] tracks) in TRANSFORM_TRACKS)
        {
            foreach (TransformTrack track in tracks)
            {
                if (string.Equals(track.binding, binding, StringComparison.Ordinal))
                {
                    return $"{label} {track.label}";
                }
            }
        }
        return binding;
    }

    private readonly record struct TransformTrack(
        string binding,
        string label,
        AnimationValue value
    );
}

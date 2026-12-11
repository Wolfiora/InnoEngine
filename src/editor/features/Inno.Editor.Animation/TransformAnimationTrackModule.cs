using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Animation;
using Inno.Editor.Interactions;
using Inno.Runtime;

namespace Inno.Editor.Animation;

[EditorModule("animation.transform-tracks", order: 171)]
internal sealed class TransformAnimationTrackModule : EditorModule
{
    private readonly List<IDisposable> m_registrations = [];

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        AnimationDocuments documents = context.modules.Get<AnimationDocuments>();
        RegisterGroup(
            "Local Position",
            "XYZ",
            TransformAnimationBindings.POSITION,
            new AnimationValue(AnimationValueKind.Vector3, 0f),
            [TransformAnimationBindings.POSITION_X, TransformAnimationBindings.POSITION_Y, TransformAnimationBindings.POSITION_Z],
            0f
        );
        RegisterGroup(
            "Local Rotation",
            "Quaternion",
            TransformAnimationBindings.ROTATION,
            new AnimationValue(AnimationValueKind.Quaternion, 0f, w: 1f),
            [TransformAnimationBindings.ROTATION_X, TransformAnimationBindings.ROTATION_Y, TransformAnimationBindings.ROTATION_Z],
            0f,
            " (°)"
        );
        RegisterGroup(
            "Local Scale",
            "XYZ",
            TransformAnimationBindings.SCALE,
            new AnimationValue(AnimationValueKind.Vector3, 1f, 1f, 1f),
            [TransformAnimationBindings.SCALE_X, TransformAnimationBindings.SCALE_Y, TransformAnimationBindings.SCALE_Z],
            1f
        );

        void RegisterGroup(
            string title,
            string combinedLabel,
            string combinedBinding,
            AnimationValue combinedValue,
            string[] axes,
            float axisValue,
            string axisSuffix = ""
        ) {
            Register(combinedBinding, title, combinedLabel, title, combinedValue, axes);
            for (int i = 0; i < axes.Length; i++)
            {
                string axis = $"{"XYZ"[i]}{axisSuffix}";
                var value = new AnimationValue(AnimationValueKind.Scalar, axisValue);
                Register(axes[i], title, axis, $"{title} {axis}", value, [combinedBinding]);
            }
        }

        void Register(
            string binding,
            string group,
            string item,
            string title,
            AnimationValue initialValue,
            IReadOnlyList<string> conflicts
        ) => m_registrations.Add(
            documents.RegisterTrackEditor(new TransformTrack(binding, title, ["Transform", group, item], initialValue, conflicts))
        );
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        foreach (IDisposable registration in m_registrations.AsEnumerable().Reverse())
        {
            registration.Dispose();
        }
        m_registrations.Clear();
    }

    private sealed class TransformTrack(
        string binding,
        string title,
        IReadOnlyList<string> path,
        AnimationValue value,
        IReadOnlyList<string> conflicts
    ) : AnimationTrackEditor
    {
        /// <inheritdoc/>
        public override string bindingID => binding;

        /// <inheritdoc/>
        public override string label => title;

        /// <inheritdoc/>
        public override IReadOnlyList<string> menuPath => path;

        /// <inheritdoc/>
        public override AnimationValue? numericInitialValue => value;

        /// <inheritdoc/>
        public override IReadOnlyList<string> conflictingBindings => conflicts;
    }
}

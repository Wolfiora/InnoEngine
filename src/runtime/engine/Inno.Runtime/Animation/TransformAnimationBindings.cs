using Inno.Animation;
using Inno.Core.Mathematics;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Runtime;

/// <summary>
/// Defines the built-in binding IDs for a scene object's local transform.
/// </summary>
public static class TransformAnimationBindings
{
    /// <summary>
    /// Animates all three local position axes.
    /// </summary>
    public const string POSITION = "inno.transform.position";

    /// <summary>
    /// Animates the local position X axis.
    /// </summary>
    public const string POSITION_X = "inno.transform.position.x";

    /// <summary>
    /// Animates the local position Y axis.
    /// </summary>
    public const string POSITION_Y = "inno.transform.position.y";

    /// <summary>
    /// Animates the local position Z axis.
    /// </summary>
    public const string POSITION_Z = "inno.transform.position.z";

    /// <summary>
    /// Animates local rotation as a quaternion.
    /// </summary>
    public const string ROTATION = "inno.transform.rotation";

    /// <summary>
    /// Animates the local rotation X axis in degrees.
    /// </summary>
    public const string ROTATION_X = "inno.transform.rotation.x";

    /// <summary>
    /// Animates the local rotation Y axis in degrees.
    /// </summary>
    public const string ROTATION_Y = "inno.transform.rotation.y";

    /// <summary>
    /// Animates the local rotation Z axis in degrees.
    /// </summary>
    public const string ROTATION_Z = "inno.transform.rotation.z";

    /// <summary>
    /// Animates all three local scale axes.
    /// </summary>
    public const string SCALE = "inno.transform.scale";

    /// <summary>
    /// Animates the local scale X axis.
    /// </summary>
    public const string SCALE_X = "inno.transform.scale.x";

    /// <summary>
    /// Animates the local scale Y axis.
    /// </summary>
    public const string SCALE_Y = "inno.transform.scale.y";

    /// <summary>
    /// Animates the local scale Z axis.
    /// </summary>
    public const string SCALE_Z = "inno.transform.scale.z";

    internal static void Apply(
        Transform transform,
        AnimationControllerPlayback playback
    ) {
        ApplyValue(POSITION);
        ApplyValue(POSITION_X);
        ApplyValue(POSITION_Y);
        ApplyValue(POSITION_Z);
        ApplyValue(ROTATION);
        ApplyValue(ROTATION_X);
        ApplyValue(ROTATION_Y);
        ApplyValue(ROTATION_Z);
        ApplyValue(SCALE);
        ApplyValue(SCALE_X);
        ApplyValue(SCALE_Y);
        ApplyValue(SCALE_Z);

        void ApplyValue(string binding)
        {
            if (playback.TrySampleValue(binding, out AnimationValue value))
            {
                _ = TryApply(transform, binding, value);
            }
        }
    }

    private static bool TryApply(
        Transform transform,
        string binding,
        AnimationValue value
    ) {
        switch (binding, value.kind)
        {
            case (POSITION, AnimationValueKind.Vector3):
                transform.localPosition = new Vector3(value.x, value.y, value.z);
                return true;
            case (POSITION_X, AnimationValueKind.Scalar):
                transform.localPosition = WithAxis(transform.localPosition, 'X', value.x);
                return true;
            case (POSITION_Y, AnimationValueKind.Scalar):
                transform.localPosition = WithAxis(transform.localPosition, 'Y', value.x);
                return true;
            case (POSITION_Z, AnimationValueKind.Scalar):
                transform.localPosition = WithAxis(transform.localPosition, 'Z', value.x);
                return true;
            case (ROTATION, AnimationValueKind.Quaternion):
                transform.localRotation = new Quaternion(value.x, value.y, value.z, value.w);
                return true;
            case (ROTATION_X, AnimationValueKind.Scalar):
                transform.localEulerAnglesXYZDegrees = WithAxis(transform.localEulerAnglesXYZDegrees, 'X', value.x);
                return true;
            case (ROTATION_Y, AnimationValueKind.Scalar):
                transform.localEulerAnglesXYZDegrees = WithAxis(transform.localEulerAnglesXYZDegrees, 'Y', value.x);
                return true;
            case (ROTATION_Z, AnimationValueKind.Scalar):
                transform.localEulerAnglesXYZDegrees = WithAxis(transform.localEulerAnglesXYZDegrees, 'Z', value.x);
                return true;
            case (SCALE, AnimationValueKind.Vector3):
                transform.localScale = new Vector3(value.x, value.y, value.z);
                return true;
            case (SCALE_X, AnimationValueKind.Scalar):
                transform.localScale = WithAxis(transform.localScale, 'X', value.x);
                return true;
            case (SCALE_Y, AnimationValueKind.Scalar):
                transform.localScale = WithAxis(transform.localScale, 'Y', value.x);
                return true;
            case (SCALE_Z, AnimationValueKind.Scalar):
                transform.localScale = WithAxis(transform.localScale, 'Z', value.x);
                return true;
            default:
                return false;
        }
    }

    private static Vector3 WithAxis(
        Vector3 previous,
        char axis,
        float value
    ) => axis switch
    {
        'X' => new Vector3(value, previous.y, previous.z),
        'Y' => new Vector3(previous.x, value, previous.z),
        _ => new Vector3(previous.x, previous.y, value)
    };

    /// <summary>
    /// Resolves either a Transform or its owning GameObject.
    /// </summary>
    public abstract class Provider : AnimationBindingProvider
    {
        private readonly string m_binding;

        /// <summary>
        /// Creates a provider for one of the built-in Transform binding IDs.
        /// </summary>
        /// <param name="binding">
        /// The binding implemented by this provider.
        /// </param>
        protected Provider(string binding)
        {
            m_binding = binding;
        }

        /// <inheritdoc/>
        public override bool TryApply(
            AnimationTarget target,
            AnimationValue value
        ) {
            Transform? transform = target.Resolve<Transform>() ?? target.Resolve<GameObject>()?.transform;
            return transform is not null && TransformAnimationBindings.TryApply(transform, m_binding, value);
        }
    }

    /// <summary>
    /// Applies all three local position axes.
    /// </summary>
    [AnimationBindingProvider(POSITION, POSITION, AnimationValueKind.Vector3)]
    public sealed class PositionBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public PositionBinding()
            : base(POSITION) {}
    }

    /// <summary>
    /// Applies the local position X axis.
    /// </summary>
    [AnimationBindingProvider(POSITION_X, POSITION_X, AnimationValueKind.Scalar)]
    public sealed class PositionXBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public PositionXBinding()
            : base(POSITION_X) {}
    }

    /// <summary>
    /// Applies the local position Y axis.
    /// </summary>
    [AnimationBindingProvider(POSITION_Y, POSITION_Y, AnimationValueKind.Scalar)]
    public sealed class PositionYBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public PositionYBinding()
            : base(POSITION_Y) {}
    }

    /// <summary>
    /// Applies the local position Z axis.
    /// </summary>
    [AnimationBindingProvider(POSITION_Z, POSITION_Z, AnimationValueKind.Scalar)]
    public sealed class PositionZBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public PositionZBinding()
            : base(POSITION_Z) {}
    }

    /// <summary>
    /// Applies local rotation as a quaternion.
    /// </summary>
    [AnimationBindingProvider(ROTATION, ROTATION, AnimationValueKind.Quaternion)]
    public sealed class RotationBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public RotationBinding()
            : base(ROTATION) {}
    }

    /// <summary>
    /// Applies the local rotation X axis in degrees.
    /// </summary>
    [AnimationBindingProvider(ROTATION_X, ROTATION_X, AnimationValueKind.Scalar)]
    public sealed class RotationXBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public RotationXBinding()
            : base(ROTATION_X) {}
    }

    /// <summary>
    /// Applies the local rotation Y axis in degrees.
    /// </summary>
    [AnimationBindingProvider(ROTATION_Y, ROTATION_Y, AnimationValueKind.Scalar)]
    public sealed class RotationYBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public RotationYBinding()
            : base(ROTATION_Y) {}
    }

    /// <summary>
    /// Applies the local rotation Z axis in degrees.
    /// </summary>
    [AnimationBindingProvider(ROTATION_Z, ROTATION_Z, AnimationValueKind.Scalar)]
    public sealed class RotationZBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public RotationZBinding()
            : base(ROTATION_Z) {}
    }

    /// <summary>
    /// Applies all three local scale axes.
    /// </summary>
    [AnimationBindingProvider(SCALE, SCALE, AnimationValueKind.Vector3)]
    public sealed class ScaleBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public ScaleBinding()
            : base(SCALE) {}
    }

    /// <summary>
    /// Applies the local scale X axis.
    /// </summary>
    [AnimationBindingProvider(SCALE_X, SCALE_X, AnimationValueKind.Scalar)]
    public sealed class ScaleXBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public ScaleXBinding()
            : base(SCALE_X) {}
    }

    /// <summary>
    /// Applies the local scale Y axis.
    /// </summary>
    [AnimationBindingProvider(SCALE_Y, SCALE_Y, AnimationValueKind.Scalar)]
    public sealed class ScaleYBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public ScaleYBinding()
            : base(SCALE_Y) {}
    }

    /// <summary>
    /// Applies the local scale Z axis.
    /// </summary>
    [AnimationBindingProvider(SCALE_Z, SCALE_Z, AnimationValueKind.Scalar)]
    public sealed class ScaleZBinding : Provider
    {
        /// <summary>
        /// Creates the built-in binding provider.
        /// </summary>
        public ScaleZBinding()
            : base(SCALE_Z) {}
    }
}

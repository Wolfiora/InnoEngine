using System;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;

namespace Inno.Animation.Tests;

public sealed class AnimationSegmentTests
{
    private readonly AnimationSampling m_animationSampling = new();

    [Theory]
    [InlineData(false, 0f)]
    [InlineData(true, 2.5f)]
    public void KeysHoldByDefaultAndOnlyApplyTheirOwnCurve(
        bool hasCurve,
        float expected
    ) {
        var track = new AnimationTrack(
            "scalar",
            [
                new AnimationKeyframe(0f, Scalar(0f)) { outgoingCurve = hasCurve ? new AnimationBezierCurve() : null },
                new AnimationKeyframe(1f, Scalar(10f)),
                new AnimationKeyframe(2f, Scalar(20f))
            ]
        );

        Assert.Equal(0f, m_animationSampling.SampleTrack(track, 0f).x);
        Assert.Equal(expected, m_animationSampling.SampleTrack(track, 0.25f).x);
        Assert.Equal(10f, m_animationSampling.SampleTrack(track, 1f).x);
        Assert.Equal(10f, m_animationSampling.SampleTrack(track, 1.25f).x);
        Assert.Equal(20f, m_animationSampling.SampleTrack(track, 2f).x);

        Assert.Equal(10f, m_animationSampling.SampleTrack(track, 1.99f).x);
        Assert.Equal(20f, m_animationSampling.SampleTrack(track, 2f).x);
    }

    [Fact]
    public void BezierUsesTimeHandlesAndOnlyChangesItsOutgoingSegment()
    {
        var curve = new AnimationBezierCurve { x1 = 0f, y1 = 0f, x2 = 0f, y2 = 1f };
        var track = new AnimationTrack(
            "scalar",
            [
                new AnimationKeyframe(0f, Scalar(0f))
                {
                    outgoingCurve = curve
                },
                new AnimationKeyframe(1f, Scalar(10f)),
                new AnimationKeyframe(2f, Scalar(20f))
            ]
        );

        Assert.Equal(0f, m_animationSampling.SampleTrack(track, 0f).x);
        Assert.Equal(5f, m_animationSampling.SampleTrack(track, 0.125f).x, 4);
        Assert.Equal(10f, m_animationSampling.SampleTrack(track, 1f).x);
        Assert.Equal(10f, m_animationSampling.SampleTrack(track, 1.25f).x);

        track.keyframes[0].outgoingCurve = curve with { x1 = float.NaN };
        Assert.Throws<InvalidOperationException>(() => new AnimationTrack("scalar", track.keyframes));
    }

    [Fact]
    public void QuaternionInterpolationAndWeightedBlendsKeepEquivalentRotations()
    {
        var left = new AnimationValue(AnimationValueKind.Quaternion, 0f, 0f, 1f, 0f);
        var opposite = new AnimationValue(AnimationValueKind.Quaternion, 0f, 0f, -1f, 0f);
        Assert.Equal(left, m_animationSampling.Interpolate(left, opposite, 0.5f));

        var half = new AnimationValue(AnimationValueKind.Quaternion, 0f, 0f, 0.5f, 0f);
        AnimationValue blended = m_animationSampling.AddWeighted(half, opposite, 0.5f);
        Assert.Equal(left, m_animationSampling.CompleteWeighted(blended, 1f));
    }

    [Fact]
    public void ExtensionSamplingPreservesHeldKeysAndReportsFractionalSegmentProgress()
    {
        var first = new AnimationExtensionKey
        {
            frame = 2,
            outgoingTransitionID = "test.crossfade",
            outgoingCurve = new AnimationBezierCurve { x1 = 0f, y1 = 1f, x2 = 0f, y2 = 1f }
        };
        var clear = new AnimationExtensionKey { frame = 4 };
        var track = new AnimationExtensionTrack { bindingId = "custom", keys = [first, clear] };
        var motion = new AnimationMotion { sampleRate = 10, frameCount = 10, extensionTracks = [track] };
        var state = new AnimationState { motionID = motion.id };
        var controller = new AnimationAsset { defaultState = state.id, states = [state], motions = [motion] };
        var playback = new AnimationControllerPlayback(controller);

        Assert.Null(track.Sample(1));
        Assert.Same(first, track.SampleSegment(1.5).right);
        Assert.Same(first, track.Sample(3));
        playback.Advance(0.25);
        Assert.True(playback.TrySampleExtensionSegment("custom", out AnimationExtensionSegment segment));
        Assert.Equal("test.crossfade", segment.transitionID);
        Assert.Same(first, segment.left);
        Assert.Same(clear, segment.right);
        Assert.Equal(0.25f, segment.progress);
        Assert.InRange(segment.transitionProgress, 0.94f, 0.96f);
        AnimationExtensionKey? applied = null;
        bool Hold(
            AnimationTarget target,
            AnimationExtensionKey key
        ) {
            applied = key;
            return true;
        }
        Assert.False(track.SampleSegment(1.5).TryApply(default, Hold));
        Assert.True(segment.TryApply(default, Hold, new Crossfade()));
        Assert.Null(applied);
        Assert.True(segment.TryApply(default, Hold));
        Assert.Same(first, applied);
        first.outgoingTransitionID = "test.unavailable";
        Assert.True(segment.TryApply(default, Hold, new Crossfade()));
        Assert.Same(first, applied);

        playback.Advance(0.15);
        Assert.True(playback.TrySampleExtensionSegment("custom", out segment));
        Assert.Same(clear, segment.left);
        Assert.Null(segment.right);
        Assert.Null(segment.transitionID);
        Assert.True(playback.TrySampleExtension("custom", out AnimationExtensionKey? held));
        Assert.Same(clear, held);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "test.crossfade")]
    public void CurrentKeyframesRoundTrip(
        bool hasCurve,
        string? transitionID
    ) {
        using var modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(AnimationAsset).Assembly)
        });
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());
        var numeric = new AnimationKeyframe(0.5f, Scalar(3f))
        {
            outgoingCurve = hasCurve
                            ? new AnimationBezierCurve { x1 = 0.4f, y1 = 0f, x2 = 0.5f, y2 = 1f }
                            : null
        };
        var extension = new AnimationExtensionKey
        {
            frame = 2,
            outgoingTransitionID = transitionID,
            outgoingCurve = transitionID is not null ? new AnimationBezierCurve() : null
        };
        byte[] data = serialization.Encode(writer =>
        {
            writer.Write("numeric", numeric);
            writer.Write("extension", extension);
        });
        (AnimationKeyframe decodedNumeric, AnimationExtensionKey decodedExtension) = serialization.Decode(
            data,
            reader => (reader.Read<AnimationKeyframe>("numeric"), reader.Read<AnimationExtensionKey>("extension"))
        );
        Assert.Equal(numeric.time, decodedNumeric.time);
        Assert.Equal(numeric.value, decodedNumeric.value);
        Assert.Equal(numeric.outgoingCurve, decodedNumeric.outgoingCurve);
        Assert.Equal(extension.id, decodedExtension.id);
        Assert.Equal(extension.frame, decodedExtension.frame);
        Assert.Null(decodedExtension.value);
        Assert.Equal(transitionID, decodedExtension.outgoingTransitionID);
        Assert.Equal(extension.outgoingCurve, decodedExtension.outgoingCurve);
    }

    [Fact]
    public void ControllerPropertiesRoundTripAsAuthored()
    {
        using var modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(AnimationAsset).Assembly)
        });
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());
        var state = new AnimationState { color = 0xFFEE_7788 };
        var parameter = new AnimationParameter { name = "Speed", isFloat = true, defaultFloat = 0.5f };
        var controller = new AnimationAsset { defaultState = state.id, states = [state], parameters = [parameter] };
        var restored = new AnimationAsset();

        byte[] data = serialization.CapturePropertiesData(controller);
        serialization.RestorePropertiesData(restored, data);

        restored.Validate();
        Assert.Equal(state.color, Assert.Single(restored.states).color);
        Assert.True(restored.parameters.SetEquals(controller.parameters));
    }

    private static AnimationValue Scalar(float value) => new(AnimationValueKind.Scalar, value);

    private sealed class Crossfade : IAnimationExtensionTransition
    {
        public bool TryApplySegment(
            AnimationTarget target,
            AnimationExtensionSegment segment
        ) => segment.transitionID == "test.crossfade";
    }
}

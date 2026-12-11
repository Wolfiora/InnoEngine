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
    [Theory]
    [InlineData(AnimationInterpolation.Step, 0f)]
    [InlineData(AnimationInterpolation.Linear, 2.5f)]
    [InlineData(AnimationInterpolation.EaseIn, 0.625f)]
    [InlineData(AnimationInterpolation.EaseOut, 4.375f)]
    [InlineData(AnimationInterpolation.SmoothStep, 1.5625f)]
    public void KeyOverridesItsOutgoingSegmentOnly(
        AnimationInterpolation interpolation,
        float expected
    ) {
        var track = new AnimationTrack(
            "scalar",
            AnimationInterpolation.Linear,
            [
                new AnimationKeyframe(0f, Scalar(0f)) { outgoingInterpolation = interpolation },
                new AnimationKeyframe(1f, Scalar(10f)),
                new AnimationKeyframe(2f, Scalar(20f))
            ]
        );

        Assert.Equal(0f, AnimationSampling.SampleTrack(track, 0f).x);
        Assert.Equal(expected, AnimationSampling.SampleTrack(track, 0.25f).x);
        Assert.Equal(10f, AnimationSampling.SampleTrack(track, 1f).x);
        Assert.Equal(12.5f, AnimationSampling.SampleTrack(track, 1.25f).x);
        Assert.Equal(20f, AnimationSampling.SampleTrack(track, 2f).x);

        track.interpolation = AnimationInterpolation.Step;
        Assert.Equal(10f, AnimationSampling.SampleTrack(track, 1.99f).x);
        Assert.Equal(20f, AnimationSampling.SampleTrack(track, 2f).x);
    }

    [Fact]
    public void QuaternionInterpolationAndWeightedBlendsKeepEquivalentRotations()
    {
        var left = new AnimationValue(AnimationValueKind.Quaternion, 0f, 0f, 1f, 0f);
        var opposite = new AnimationValue(AnimationValueKind.Quaternion, 0f, 0f, -1f, 0f);
        Assert.Equal(left, AnimationSampling.Interpolate(left, opposite, 0.5f));

        var half = new AnimationValue(AnimationValueKind.Quaternion, 0f, 0f, 0.5f, 0f);
        AnimationValue blended = AnimationSampling.AddWeighted(half, opposite, 0.5f);
        Assert.Equal(left, AnimationSampling.CompleteWeighted(blended, 1f));
    }

    [Fact]
    public void ExtensionSamplingPreservesHeldKeysAndReportsFractionalSegmentProgress()
    {
        var first = new AnimationExtensionKey { frame = 2, outgoingTransitionID = "test.crossfade" };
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

    [Fact]
    public void LegacyBinaryKeysInheritDefaultsAndExplicitOverridesRoundTrip()
    {
        using var modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(AnimationAsset).Assembly)
        });
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());
        Guid id = Guid.NewGuid();
        byte[] legacy = serialization.Encode(writer =>
        {
            writer.WriteObject("numeric", key =>
            {
                key.Write("time", 0.5f);
                key.Write("value", Scalar(3f));
            });
            writer.WriteObject("extension", key =>
            {
                key.Write("id", id);
                key.Write("frame", 2);
                key.Write<AnimationExtensionValue?>("value", null);
            });
        });
        (AnimationKeyframe numeric, AnimationExtensionKey extension) = serialization.Decode(
            legacy,
            reader => (reader.Read<AnimationKeyframe>("numeric"), reader.Read<AnimationExtensionKey>("extension"))
        );
        Assert.Equal(0.5f, numeric.time);
        Assert.Equal(Scalar(3f), numeric.value);
        Assert.Null(numeric.outgoingInterpolation);
        Assert.Equal(id, extension.id);
        Assert.Equal(2, extension.frame);
        Assert.Null(extension.value);
        Assert.Null(extension.outgoingTransitionID);

        numeric.outgoingInterpolation = AnimationInterpolation.EaseOut;
        extension.outgoingTransitionID = "test.crossfade";
        byte[] updated = serialization.Encode(writer =>
        {
            writer.Write("numeric", numeric);
            writer.Write("extension", extension);
        });
        AnimationKeyframe updatedNumeric = serialization.Decode(updated, reader => reader.Read<AnimationKeyframe>("numeric"));
        AnimationExtensionKey updatedExtension = serialization.Decode(updated, reader => reader.Read<AnimationExtensionKey>("extension"));
        Assert.Equal(AnimationInterpolation.EaseOut, updatedNumeric.outgoingInterpolation);
        Assert.Equal("test.crossfade", updatedExtension.outgoingTransitionID);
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

using System;
using Xunit;

namespace Inno.Animation.Tests;

public sealed class AnimationControllerTests
{
    [Fact]
    public void MotionSamplesDirectlyWithoutAStateGraph()
    {
        var clear = new AnimationExtensionKey { frame = 4 };
        AnimationMotion motion = CreateMotion(0f, 10f, clear);
        var asset = new AnimationAsset { motions = [motion] };

        asset.Validate();

        Assert.True(motion.TrySampleValue("opacity", 0.3d, out AnimationValue sample));
        Assert.Equal(3f, sample.x, 4);
        Assert.True(motion.TrySampleExtension("sprite", 0.3d, out AnimationExtensionKey? before));
        Assert.Null(before);
        Assert.True(motion.TrySampleExtension("sprite", 0.45d, out AnimationExtensionKey? held));
        Assert.Same(clear, held);
        Assert.Null(held!.value);
        Assert.True(motion.TrySampleExtension("sprite", 1.1d, out AnimationExtensionKey? looped));
        Assert.Null(looped);
        Assert.False(motion.TrySampleExtension("missing", 0.45d, out _));
    }

    [Fact]
    public void OrderedExitTransitionUsesIndependentClocksAndDominantDiscreteMotion()
    {
        var fromKey = new AnimationExtensionKey();
        var toKey = new AnimationExtensionKey();
        AnimationMotion from = CreateMotion(0f, 10f, fromKey);
        AnimationMotion to = CreateMotion(10f, 20f, toKey);
        var condition = new AnimationParameter { defaultBool = false };
        var start = new AnimationState { motionID = from.id };
        var end = new AnimationState { motionID = to.id, speed = 2f };
        var unused = new AnimationState();
        var transition = new AnimationTransition
        {
            to = end.id,
            hasExitTime = true,
            exitTime = 0.25f,
            durationSeconds = 0.5f,
            conditions = [new AnimationCondition { parameterID = condition.id, value = true }]
        };
        var asset = new AnimationAsset
        {
            defaultState = start.id,
            motions = [from, to],
            parameters = [condition],
            states = [start, end, unused],
            transitions =
            [
                transition,
                new AnimationTransition { from = start.id, to = unused.id, hasExitTime = true, exitTime = 0.25f }
            ]
        };

        asset.Validate();
        var playback = new AnimationControllerPlayback(asset);
        Assert.True(playback.SetBool(condition.id, true));

        playback.Advance(0.125d);
        Assert.Equal(Guid.Empty, playback.status.transition);

        playback.Advance(0.125d);
        Assert.Equal(transition.id, playback.status.transition);
        Assert.True(playback.TrySampleExtension("sprite", out AnimationExtensionKey? outgoing));
        Assert.Same(fromKey, outgoing);

        playback.Advance(0.25d);
        Assert.Equal(0.5f, playback.status.transitionProgress);
        Assert.True(playback.TrySampleValue("opacity", out AnimationValue mixed));
        Assert.Equal(10f, mixed.x, 4);
        Assert.True(playback.TrySampleExtension("sprite", out AnimationExtensionKey? incoming));
        Assert.Same(toKey, incoming);

        playback.Advance(0.25d);
        Assert.Equal(end.id, playback.state);
        Assert.Equal(1d, playback.status.stateSeconds);
    }

    [Fact]
    public void BlendTreeBlendsNumericTracksAndSelectsOneDiscreteChild()
    {
        var lowerKey = new AnimationExtensionKey();
        var upperKey = new AnimationExtensionKey();
        AnimationMotion lower = CreateMotion(10f, 10f, lowerKey);
        AnimationMotion upper = CreateMotion(30f, 30f, upperKey);
        var weight = new AnimationParameter { isFloat = true, defaultFloat = 0.5f };
        var tree = new AnimationBlendTree
        {
            parameterID = weight.id,
            children =
            [
                new AnimationBlendChild { motionID = lower.id },
                new AnimationBlendChild { motionID = upper.id, threshold = 1f }
            ]
        };
        var state = new AnimationState { motionID = tree.id };
        var asset = new AnimationAsset
        {
            defaultState = state.id,
            motions = [lower, upper],
            states = [state],
            parameters = [weight],
            blendTrees = [tree]
        };

        asset.Validate();
        var playback = new AnimationControllerPlayback(asset);
        Assert.True(playback.TrySampleValue("opacity", out AnimationValue average));
        Assert.Equal(20f, average.x);
        Assert.True(playback.TrySampleExtension("sprite", out AnimationExtensionKey? middle));
        Assert.Same(lowerKey, middle);

        Assert.True(playback.SetFloat(weight.id, 0.75f));
        Assert.True(playback.TrySampleValue("opacity", out AnimationValue weighted));
        Assert.Equal(25f, weighted.x);
        Assert.True(playback.TrySampleExtension("sprite", out AnimationExtensionKey? dominant));
        Assert.Same(upperKey, dominant);
    }

    [Fact]
    public void ParameterNamesAreUniqueAcrossKinds()
    {
        var asset = new AnimationAsset
        {
            parameters = [new AnimationParameter { name = "Speed" }, new AnimationParameter { name = "Speed", isFloat = true }]
        };

        Assert.Throws<InvalidOperationException>(asset.Validate);
    }

    [Fact]
    public void ParameterValuesBelongToOnePlaybackInstance()
    {
        var flag = new AnimationParameter { name = "Running" };
        var speed = new AnimationParameter { name = "Speed", isFloat = true, defaultFloat = 0.5f };
        var asset = new AnimationAsset { parameters = [flag, speed] };
        var playback = new AnimationControllerPlayback(asset);

        Assert.True(playback.SetBool(flag.id, true));
        Assert.True(playback.SetFloat(speed.id, 2f));
        Assert.True(playback.TryGetBool(flag.id, out bool enabled));
        Assert.True(enabled);
        Assert.True(playback.TryGetFloat(speed.id, out float value));
        Assert.Equal(2f, value);
        Assert.False(playback.TryGetFloat(flag.id, out _));

        var restarted = new AnimationControllerPlayback(asset);
        Assert.True(restarted.TryGetBool(flag.id, out enabled));
        Assert.False(enabled);
        Assert.True(restarted.TryGetFloat(speed.id, out value));
        Assert.Equal(0.5f, value);
    }

    private static AnimationMotion CreateMotion(
        float first,
        float last,
        AnimationExtensionKey key
    ) => new()
    {
        sampleRate = 10,
        frameCount = 10,
        tracks = [new AnimationTrack("opacity", [
            new AnimationKeyframe(0f, new AnimationValue(AnimationValueKind.Scalar, first)) { outgoingCurve = AnimationBezierCurve.linear },
            new AnimationKeyframe(1f, new AnimationValue(AnimationValueKind.Scalar, last))
        ])],
        extensionTracks = [new AnimationExtensionTrack { bindingId = "sprite", keys = [key] }]
    };
}

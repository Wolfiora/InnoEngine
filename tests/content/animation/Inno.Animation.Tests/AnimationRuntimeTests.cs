using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Inno.Animation.Runtime;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Testing.Runtime;

namespace Inno.Animation.Tests;

public sealed class AnimationRuntimeTests
{
    [Fact]
    public void RecreatedPlaybackOwnerRejectsAHandleWithTheSameSlotAndGeneration()
    {
        var first = new AnimationPlaybackAllocator();
        AnimationPlaybackHandle stale = first.Create(0, 1);
        var next = new AnimationPlaybackAllocator();
        Assert.NotEqual(first.generation, next.generation);
        Assert.Equal((-1, 0u), next.Decode(stale));
        Assert.Equal((0, 1u), next.Decode(next.Create(0, 1)));
    }

    [Fact]
    public void PlaybackAdmissionReusesRetiredSlotsWithoutReusingHandles()
    {
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(
            new EventDispatcher(),
            new RecordingSink(),
            new AnimationRuntimeOptions(maxPlaybacks: 1)
        );
        AnimationPlaybackHandle previous = default;
        for (int frame = 0; frame < 256; frame++)
        {
            AnimationPlaybackHandle current = runtime.Play(CreateClip(), AnimationTarget.samplingOnly);
            Assert.NotEqual(previous, current);
            Assert.Throws<InvalidOperationException>(() => runtime.Play(CreateClip(), AnimationTarget.samplingOnly));
            Assert.Equal(1, runtime.playbackCount);
            Assert.True(runtime.Stop(current));
            Assert.False(runtime.Stop(previous));
            Assert.Equal(0, runtime.playbackCount);
            previous = current;
        }
        Assert.Equal(256, runtime.rejectedPlaybacks);
    }

    [Fact]
    public void RuntimeSamplesLinearlyAndRejectsRetiredHandles()
    {
        var events = new EventDispatcher();
        var sink = new RecordingSink();
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(events, sink);
        AnimationPlaybackHandle handle = runtime.Play(CreateClip(), AnimationTarget.samplingOnly);

        runtime.Update(0.5f, 0.5f);

        AnimationSample sample = Assert.Single(sink.lastSamples);
        Assert.Equal("visual.opacity", sample.binding.value);
        Assert.Equal(0.5f, sample.value.x, 4);
        Assert.True(runtime.TryGetState(handle, out AnimationPlaybackState state, out float time));
        Assert.Equal(AnimationPlaybackState.Playing, state);
        Assert.Equal(0.5f, time, 4);
        Assert.True(runtime.Stop(handle));
        Assert.False(runtime.TryGetState(handle, out _, out _));

        AnimationPlaybackHandle replacement = runtime.Play(CreateClip(), AnimationTarget.samplingOnly);
        Assert.NotEqual(handle, replacement);
        Assert.False(runtime.Stop(handle));
    }

    [Fact]
    public void HighestLayerWinsAndEqualLayerValuesBlendByWeight()
    {
        var sink = new RecordingSink();
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(new EventDispatcher(), sink);
        _ = runtime.Play(CreateConstantClip(0f), AnimationTarget.samplingOnly, new AnimationPlayOptions
        {
            speed = 1f,
            weight = 1f,
            layer = 0,
            clock = AnimationClock.Scaled
        });
        _ = runtime.Play(CreateConstantClip(0.25f), AnimationTarget.samplingOnly, new AnimationPlayOptions
        {
            speed = 1f,
            weight = 1f,
            layer = 2,
            clock = AnimationClock.Scaled
        });
        _ = runtime.Play(CreateConstantClip(0.75f), AnimationTarget.samplingOnly, new AnimationPlayOptions
        {
            speed = 1f,
            weight = 3f / 4f,
            layer = 2,
            clock = AnimationClock.Scaled
        });

        runtime.Update(0f, 0f);

        AnimationSample sample = Assert.Single(sink.lastSamples);
        Assert.Equal((0.25f + (0.75f * 0.75f)) / 1.75f, sample.value.x, 4);
    }

    [Fact]
    public void MarkerIsQueuedAndNaturalCompletionInvalidatesPlayback()
    {
        var dispatcher = new EventDispatcher();
        using EventHub hub = dispatcher.CreateHub();
        List<AnimationMarkerEvent> markers = [];
        using IDisposable subscription = hub.Listen<AnimationMarkerEvent>(markers.Add);
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(dispatcher, new RecordingSink());
        AnimationPlaybackHandle handle = runtime.Play(CreateClip(), AnimationTarget.samplingOnly);

        runtime.Update(1f, 1f);
        dispatcher.Flush();

        AnimationMarkerEvent marker = Assert.Single(markers);
        Assert.Equal("midpoint", marker.eventID);
        Assert.Equal(handle, marker.playback);
        Assert.False(runtime.TryGetState(handle, out _, out _));
    }

    [Fact]
    public void ClipDeliversEndMarkerAfterAnUpdateRoundsToTheEndpoint()
    {
        var events = new EventDispatcher();
        using EventHub hub = events.CreateHub();
        List<AnimationMarkerEvent> markers = [];
        using IDisposable subscription = hub.Listen<AnimationMarkerEvent>(markers.Add);
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(events, new RecordingSink());
        AnimationClipAsset clip = CreateClip();
        clip.events = [new AnimationEventMarker { time = 1f, eventId = "end" }];
        AnimationPlaybackHandle handle = runtime.Play(clip, AnimationTarget.samplingOnly);

        Assert.True(runtime.Seek(handle, MathF.BitDecrement(0.5f)));
        runtime.Update(0.5f, 0.5f);
        events.Flush();
        Assert.Empty(markers);
        Assert.True(runtime.TryGetState(handle, out _, out _));

        runtime.Update(0.5f, 0.5f);
        events.Flush();
        Assert.Equal("end", Assert.Single(markers).eventID);
        Assert.False(runtime.TryGetState(handle, out _, out _));
    }

    [Fact]
    public void ClipValidationRejectsDuplicateBindingsAndInvalidTimes()
    {
        AnimationClipAsset clip = CreateClip();
        clip.tracks = [clip.tracks[0], clip.tracks[0]];
        Assert.Throws<InvalidOperationException>(clip.Validate);

        clip = CreateClip();
        clip.tracks[0].keyframes[1] = new AnimationKeyframe(2f, new AnimationValue(AnimationValueKind.Scalar, 1f));
        Assert.Throws<InvalidOperationException>(clip.Validate);
    }

    [Fact]
    public void DestinationsDoNotBlendTogetherAndPlaybackFreezesAuthoringData()
    {
        var allocator = new IdentityAllocator();
        var first = new Destination();
        var second = new Destination();
        allocator.Register(first);
        allocator.Register(second);
        var firstTarget = new AnimationTarget(first.identity);
        var secondTarget = new AnimationTarget(second.identity);
        var sink = new RecordingSink();
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(new EventDispatcher(), sink);
        AnimationClipAsset clip = CreateConstantClip(0.25f);
        runtime.Play(clip, firstTarget);
        runtime.Play(CreateConstantClip(0.75f), secondTarget);
        clip.tracks[0].keyframes[0] = new AnimationKeyframe(0f, new AnimationValue(AnimationValueKind.Scalar, 99f));
        runtime.Update(0f, 0f);
        Assert.Equal(2, sink.lastSamples.Count);
        Assert.Equal(0.25f, sink.lastSamples.Single(sample => sample.target.Equals(firstTarget)).value.x);
        Assert.Equal(0.75f, sink.lastSamples.Single(sample => sample.target.Equals(secondTarget)).value.x);
        allocator.Unregister(first);
        allocator.Register(new Destination(), firstTarget.persistentID);
        Assert.Null(firstTarget.Resolve<Destination>());
        Assert.Throws<ArgumentException>(() => runtime.Play(clip, default));
    }

    [Fact]
    public void SharedControllerKeepsParametersClocksSnapshotsAndTriggersPerHandle()
    {
        var allocator = new IdentityAllocator();
        var first = new Destination();
        var second = new Destination();
        allocator.Register(first);
        allocator.Register(second);
        var firstTarget = new AnimationTarget(first.identity);
        var secondTarget = new AnimationTarget(second.identity);
        var sink = new RecordingSink();
        var events = new EventDispatcher();
        using EventHub hub = events.CreateHub();
        List<AnimationMarkerEvent> markers = [];
        using IDisposable subscription = hub.Listen<AnimationMarkerEvent>(markers.Add);
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(events, sink);
        AnimationClipAsset clip = CreateClip();
        var motion = new AnimationMotion { frameCount = 10, sampleRate = 10, tracks = clip.tracks, events = clip.events };
        var start = new AnimationState { motionID = motion.id };
        var end = new AnimationState();
        var trigger = new AnimationParameter { name = "Go", isTrigger = true };
        var speed = new AnimationParameter { name = "Speed", isFloat = true, defaultFloat = 0.5f };
        var asset = new AnimationAsset
        {
            motions = [motion],
            states = [start, end],
            parameters = [trigger, speed],
            defaultState = start.id,
            transitions =
            [
                new AnimationTransition
                {
                    from = start.id,
                    to = end.id,
                    conditions = [new AnimationCondition { parameterID = trigger.id, value = true }]
                },
                new AnimationTransition { from = end.id, to = start.id }
            ]
        };
        AnimationPlayOptions unscaled = AnimationPlayOptions.defaultValue;
        unscaled.clock = AnimationClock.Unscaled;
        AnimationPlaybackHandle a = runtime.Play(asset, firstTarget);
        AnimationPlaybackHandle b = runtime.Play(asset, secondTarget, unscaled);
        motion.tracks = [];
        clip.events[0].payload[0] = 99;

        Assert.True(runtime.SetFloat(a, speed.id, 2f));
        Assert.False(runtime.SetBool(a, speed.id, true));
        Assert.False(runtime.SetFloat(a, trigger.id, 2f));
        Assert.True(runtime.TryGetFloat(b, speed.id, out float untouched));
        Assert.Equal(0.5f, untouched);

        Assert.True(runtime.Pause(a));
        Assert.True(runtime.Seek(a, 0.25f));
        runtime.Update(0.25f, 0.5f);
        events.Flush();
        Assert.Equal(0.25f, sink.lastSamples.Single(sample => sample.target.Equals(firstTarget)).value.x, 4);
        Assert.Equal(0.5f, sink.lastSamples.Single(sample => sample.target.Equals(secondTarget)).value.x, 4);
        AnimationMarkerEvent marker = Assert.Single(markers);
        Assert.Equal(b, marker.playback);
        Assert.Equal((byte)1, marker.payload.Span[0]);

        Assert.True(runtime.Trigger(a, trigger.id));
        Assert.True(runtime.Resume(a));
        runtime.Update(0.25f, 0f);
        Assert.True(runtime.TryGetControllerStatus(a, out AnimationControllerStatus transitioned));
        Assert.Equal(end.id, transitioned.state);
        Assert.False(runtime.TryGetBool(a, trigger.id, out _));
        Assert.True(runtime.TryGetControllerStatus(b, out AnimationControllerStatus untouchedState));
        Assert.Equal(start.id, untouchedState.state);
        runtime.Update(0.25f, 0f);
        runtime.Update(0.25f, 0f);
        Assert.True(runtime.TryGetControllerStatus(a, out AnimationControllerStatus returned));
        Assert.Equal(start.id, returned.state);
        Assert.True(runtime.Stop(a));
        Assert.False(runtime.Trigger(a, trigger.id));
        Assert.True(runtime.TryGetControllerStatus(b, out _));
    }

    [Fact]
    public void ControllerMotionUsesAuthoredLoopAndSeekDoesNotEmitMarkers()
    {
        var events = new EventDispatcher();
        using EventHub hub = events.CreateHub();
        List<AnimationMarkerEvent> markers = [];
        using IDisposable subscription = hub.Listen<AnimationMarkerEvent>(markers.Add);
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(events, new RecordingSink());
        var motion = new AnimationMotion
        {
            frameCount = 10,
            sampleRate = 10,
            loop = true,
            events =
            [
                new AnimationEventMarker { time = 0f, eventId = "start" },
                new AnimationEventMarker { time = 1f, eventId = "end" }
            ]
        };
        var state = new AnimationState { motionID = motion.id };
        var asset = new AnimationAsset { defaultState = state.id, states = [state], motions = [motion] };
        AnimationPlaybackHandle handle = runtime.Play(asset, AnimationTarget.samplingOnly);
        Assert.True(runtime.Seek(handle, 0.75f));
        events.Flush();
        Assert.Empty(markers);
        runtime.Update(0.25f, 0.25f);
        events.Flush();
        Assert.Equal(new[] { "end", "start" }, markers.Select(marker => marker.eventID));
        Assert.All(markers, marker => Assert.Equal(handle, marker.playback));
        Assert.True(runtime.TryGetControllerStatus(handle, out _));
    }

    [Fact]
    public void CrossfadeSplitsMarkerDeliveryAtTheDominanceBoundary()
    {
        var events = new EventDispatcher();
        using EventHub hub = events.CreateHub();
        List<AnimationMarkerEvent> markers = [];
        using IDisposable subscription = hub.Listen<AnimationMarkerEvent>(markers.Add);
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(events, new RecordingSink());
        var source = new AnimationMotion
        {
            frameCount = 10,
            sampleRate = 10,
            events =
            [
                new AnimationEventMarker { time = 0.625f, eventId = "source-at-midpoint" },
                new AnimationEventMarker { time = 0.75f, eventId = "source-after-midpoint" }
            ]
        };
        var destination = new AnimationMotion
        {
            frameCount = 10,
            sampleRate = 10,
            events =
            [
                new AnimationEventMarker { time = 0.25f, eventId = "destination-before-midpoint" },
                new AnimationEventMarker { time = 0.625f, eventId = "destination-after-midpoint" }
            ]
        };
        var from = new AnimationState { motionID = source.id };
        var to = new AnimationState { motionID = destination.id };
        var asset = new AnimationAsset
        {
            defaultState = from.id,
            states = [from, to],
            motions = [source, destination],
            transitions = [new AnimationTransition { from = from.id, to = to.id, durationSeconds = 1f }]
        };
        AnimationPlaybackHandle handle = runtime.Play(asset, AnimationTarget.samplingOnly);

        runtime.Update(0.125f, 0.125f);
        runtime.Update(0.75f, 0.75f);
        events.Flush();

        Assert.Equal(new[] { "source-at-midpoint", "destination-after-midpoint" }, markers.Select(marker => marker.eventID));
        Assert.True(runtime.TryGetState(handle, out _, out float time));
        Assert.Equal(0.75f, time);
    }

    [Fact]
    public void CrossfadeDeliversLoopStartWhenTheSourceWrapsAtTheDominanceBoundary()
    {
        var events = new EventDispatcher();
        using EventHub hub = events.CreateHub();
        List<AnimationMarkerEvent> markers = [];
        using IDisposable subscription = hub.Listen<AnimationMarkerEvent>(markers.Add);
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(events, new RecordingSink());
        var source = new AnimationMotion
        {
            frameCount = 1,
            sampleRate = 3,
            loop = true,
            events = [new AnimationEventMarker { time = 0f, eventId = "source-loop" }]
        };
        var destination = new AnimationMotion { frameCount = 5, sampleRate = 3 };
        var parameter = new AnimationParameter { isFloat = true };
        var blend = new AnimationBlendTree
        {
            parameterID = parameter.id,
            children =
            [
                new AnimationBlendChild { motionID = source.id, threshold = 0f },
                new AnimationBlendChild { motionID = destination.id, threshold = 1f }
            ]
        };
        var from = new AnimationState { motionID = blend.id };
        var to = new AnimationState { motionID = destination.id };
        var asset = new AnimationAsset
        {
            defaultState = from.id,
            states = [from, to],
            motions = [source, destination],
            parameters = [parameter],
            blendTrees = [blend],
            transitions = [new AnimationTransition { from = from.id, to = to.id, durationSeconds = 1.5625f }]
        };
        AnimationPlaybackHandle handle = runtime.Play(asset, AnimationTarget.samplingOnly);
        Assert.True(runtime.SetFloat(handle, parameter.id, 0.5f));

        runtime.Update(0.21875f, 0.21875f);
        runtime.Update(1f, 1f);
        events.Flush();

        Assert.Equal("source-loop", Assert.Single(markers).eventID);
    }

    [Theory]
    [InlineData(true, 0.25f)]
    [InlineData(false, 1f)]
    public void ControllerStateReportsClipLocalTimeWhileStatusKeepsTheStateClock(
        bool loop,
        float expected
    ) {
        using AnimationModule runtime = ModuleFixture.Start<AnimationModule>(new EventDispatcher(), new RecordingSink());
        var motion = new AnimationMotion { frameCount = 10, sampleRate = 10, loop = loop };
        var state = new AnimationState { motionID = motion.id };
        var asset = new AnimationAsset { defaultState = state.id, states = [state], motions = [motion] };
        AnimationPlaybackHandle handle = runtime.Play(asset, AnimationTarget.samplingOnly);

        runtime.Update(1.25f, 1.25f);

        Assert.True(runtime.TryGetState(handle, out _, out float time));
        Assert.Equal(expected, time);
        Assert.True(runtime.TryGetControllerStatus(handle, out AnimationControllerStatus status));
        Assert.Equal(1.25d, status.stateSeconds);
    }

    private static AnimationClipAsset CreateClip()
        => new()
    {
        duration = 1f,
        tracks =
        [
            new AnimationTrack(
                "visual.opacity",
                [
                    new AnimationKeyframe(
                        0f,
                        new AnimationValue(AnimationValueKind.Scalar, 0f)
                    ) { outgoingCurve = AnimationBezierCurve.linear },
                    new AnimationKeyframe(1f, new AnimationValue(AnimationValueKind.Scalar, 1f))
                ]
            )
        ],
        events =
        [
            new AnimationEventMarker
            {
                time = 0.5f,
                eventId = "midpoint",
                payload = [1, 2, 3]
            }
        ]
    };

    private static AnimationClipAsset CreateConstantClip(float value)
        => new()
    {
        duration = 1f,
        tracks =
        [
            new AnimationTrack(
                "visual.opacity",
                [new AnimationKeyframe(0f, new AnimationValue(AnimationValueKind.Scalar, value))]
            )
        ]
    };

    private sealed class Destination : IdentityObject;

    private sealed class RecordingSink : IAnimationBindingSink
    {
        public void Apply(ReadOnlySpan<AnimationSample> samples) => lastSamples = samples.ToArray();

        internal IReadOnlyList<AnimationSample> lastSamples { get; private set; } = [];
    }
}

using System;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Animation.Runtime;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Testing.Runtime;

namespace Inno.Animation.Tests;

public sealed class AnimationRestoreTests
{
    [Fact]
    public void PreparationRebindsPausedSlotsAndRetiresHandlesOnRefresh()
    {
        using var modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(AnimationAsset).Assembly, typeof(AnimationRuntime).Assembly)
        });
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());
        using var sourceObjects = new IdentityAllocator();
        using var destinationObjects = new IdentityAllocator();
        var source = new Destination();
        var destination = new Destination();
        sourceObjects.Register(source);
        destinationObjects.Register(destination, source.identity.persistentID);
        using AnimationRuntime original = ModuleFixture.Start<AnimationRuntime>(new EventDispatcher(), new Sink());
        var events = new EventDispatcher();
        using EventHub hub = events.CreateHub();
        AnimationMarkerEvent? marker = null;
        using IDisposable listener = hub.Listen<AnimationMarkerEvent>(value => marker = value);
        var sink = new Sink();
        using AnimationRuntime candidate = ModuleFixture.Start<AnimationRuntime>(events, sink);
        var clip = new AnimationClipAsset
        {
            duration = 1f,
            tracks = [new AnimationTrack("opacity", [new AnimationKeyframe(0f, new AnimationValue(AnimationValueKind.Scalar, 7f))])],
            events = [new AnimationEventMarker { time = 0.75f, eventId = "end", payload = [42] }]
        };
        var options = new AnimationPlayOptions { clock = AnimationClock.Unscaled, weight = 1f, speed = 2f, loop = true };
        AnimationPlaybackHandle previous = original.Play(clip, new AnimationTarget(source.identity), options);
        Guid id = original.GetPlaybackID(previous);
        original.Update(0f, 0.25f);
        Assert.True(original.Pause(previous));
        clip.tracks[0].keyframes[0] = new AnimationKeyframe(0f, new AnimationValue(AnimationValueKind.Scalar, 1f));

        ReadOnlyMemory<byte> bytes = original.CapturePlayback(serialization, ResolveSource, 65_536);
        Assert.Throws<InvalidDataException>(() => original.CapturePlayback(serialization, ResolveSource, bytes.Length - 1));
        Assert.Equal(bytes.Length, original.CapturePlayback(serialization, ResolveSource, bytes.Length).Length);
        Assert.Throws<InvalidDataException>(() => original.CapturePlayback(serialization, ResolveDestination, bytes.Length));
        candidate.RestorePlayback(serialization, ResolveDestination, bytes);
        Assert.False(candidate.Stop(previous));
        Assert.True(candidate.TryResolvePlayback(id, out AnimationPlaybackHandle restored));
        Assert.Throws<InvalidDataException>(() => candidate.RestorePlayback(serialization, static _ => default, bytes));
        Assert.True(candidate.TryGetState(restored, out AnimationPlaybackState state, out float time));
        Assert.Equal(AnimationPlaybackState.Paused, state);
        Assert.Equal(0.5f, time);
        candidate.Update(0.5f, 0.5f);
        events.Flush();
        Assert.Null(marker);
        AnimationSample sample = Assert.Single(sink.lastSamples);
        Assert.Equal(7f, sample.value.x);
        Assert.Same(destination, sample.target.Resolve<Destination>());

        candidate.RestorePlayback(serialization, ResolveDestination, bytes);
        Assert.False(candidate.Resume(restored));
        Assert.True(candidate.TryResolvePlayback(id, out AnimationPlaybackHandle refreshed));
        Assert.True(candidate.Resume(refreshed));
        candidate.Update(0f, 0.125f);
        events.Flush();
        Assert.Equal(refreshed, marker?.playback);
        Assert.True(candidate.Stop(refreshed));
        AnimationPlaybackHandle replacement = candidate.Play(clip, new AnimationTarget(destination.identity));
        Assert.NotEqual(id, candidate.GetPlaybackID(replacement));
        Assert.False(candidate.TryResolvePlayback(id, out _));

        Assert.True(original.Stop(previous));
        ReadOnlyMemory<byte> empty = original.CapturePlayback(serialization, ResolveSource, 0);
        Assert.True(empty.IsEmpty);
        candidate.RestorePlayback(serialization, ResolveDestination, empty);
        Assert.Equal(0, candidate.playbackCount);
        Assert.False(candidate.Stop(replacement));

        AnimationTarget ResolveSource(Guid targetID) => new(sourceObjects.Get<Destination>(targetID)!.identity);

        AnimationTarget ResolveDestination(Guid targetID) => new(destinationObjects.Get<Destination>(targetID)!.identity);
    }

    [Fact]
    public void OnlyCompatibleCrossfadeRestoreTransfersPlaybackIdentityAndParameterValues()
    {
        var speed = new AnimationParameter { isFloat = true, name = "Speed" };
        var running = new AnimationParameter { name = "Running" };
        var idle = new AnimationState();
        var run = new AnimationState { speed = 2f };
        var fade = new AnimationTransition { from = idle.id, to = run.id, durationSeconds = 1f };
        var asset = new AnimationAsset
        {
            defaultState = idle.id,
            states = [idle, run],
            transitions = [fade],
            parameters = [speed, running]
        };
        var original = new AnimationControllerPlayback(asset);
        original.Advance(0.1d);
        original.Advance(0.25d);
        Assert.True(original.SetFloat(speed.id, 9f));
        Assert.True(original.SetBool(running.id, true));
        AnimationPlaybackSnapshot checkpoint = original.Capture();
        Assert.True(original.SetFloat(speed.id, 4f));

        var replacement = new AnimationControllerPlayback(asset);
        Guid fresh = replacement.status.playbackID;
        Assert.NotEqual(Guid.Empty, fresh);
        Assert.NotEqual(original.status.playbackID, fresh);
        asset.transitions = [];
        Assert.False(replacement.TryRestore(checkpoint));
        Assert.Equal(fresh, replacement.status.playbackID);
        asset.transitions = [fade];
        Assert.True(replacement.TryRestore(checkpoint));
        Assert.Equal(original.status, replacement.status);
        Assert.Equal(0.25f, replacement.status.transitionProgress);
        Assert.True(replacement.TryGetFloat(speed.id, out float value));
        Assert.Equal(9f, value);
        Assert.True(replacement.TryGetBool(running.id, out bool flag));
        Assert.True(flag);

        replacement.Advance(0.75d);
        Assert.Equal(run.id, replacement.status.state);
        Assert.Equal(2d, replacement.status.stateSeconds);
    }

    private sealed class Destination : IdentityObject;

    private sealed class Sink : IAnimationBindingSink
    {
        public void Apply(ReadOnlySpan<AnimationSample> samples) => lastSamples = samples.ToArray();

        internal AnimationSample[] lastSamples { get; private set; } = [];
    }
}

using System.Linq;

namespace Inno.Animation.Runtime;

public sealed partial class AnimationRuntime
{
    private static AnimationAsset CaptureController(AnimationAsset source)
        => new()
    {
        defaultState = source.defaultState,
        states = source.states.ToArray(),
        parameters = [.. source.parameters],
        transitions = source.transitions.Select(CaptureTransition).ToArray(),
        blendTrees = source.blendTrees.Select(CaptureTree).ToArray(),
        motions = source.motions.Select(CaptureMotion).ToArray()
    };

    private static AnimationTransition CaptureTransition(AnimationTransition transition)
    {
        transition.conditions = transition.conditions.ToArray();
        return transition;
    }

    private static AnimationBlendTree CaptureTree(AnimationBlendTree tree)
        => new()
    {
        id = tree.id,
        name = tree.name,
        parameterID = tree.parameterID,
        children = tree.children.ToArray()
    };

    private static AnimationMotion CaptureMotion(AnimationMotion motion)
        => new()
    {
        id = motion.id,
        name = motion.name,
        sampleRate = motion.sampleRate,
        frameCount = motion.frameCount,
        loop = motion.loop,
        tracks = motion.tracks.Select(AnimationClipSnapshot.CaptureTrack).ToArray(),
        events = motion.events.Select(AnimationClipSnapshot.CaptureMarker).ToArray(),
        extensionTracks = motion.extensionTracks.Select(CaptureExtensionTrack).ToArray()
    };

    private static AnimationExtensionTrack CaptureExtensionTrack(AnimationExtensionTrack track)
        => new()
    {
        bindingId = track.bindingId,
        keys = track.keys.Select(CaptureExtensionKey).ToArray()
    };

    private static AnimationExtensionKey CaptureExtensionKey(AnimationExtensionKey key)
        => new()
    {
        id = key.id,
        frame = key.frame,
        outgoingTransitionID = key.outgoingTransitionID,
        outgoingCurve = key.outgoingCurve,
        value = key.value is { } value ? CaptureExtensionValue(value) : null
    };

    private static AnimationExtensionValue CaptureExtensionValue(AnimationExtensionValue value)
        => new()
    {
        stableTypeID = value.stableTypeID,
        data = value.data.ToArray(),
        dependencies = value.dependencies.ToArray()
    };
}

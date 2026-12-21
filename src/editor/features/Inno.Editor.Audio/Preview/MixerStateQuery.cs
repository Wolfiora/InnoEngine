using System;
using System.Collections.Generic;
using Inno.Audio;
using Inno.Editor.Interactions;

namespace Inno.Editor.Audio;

[EditorQuery("audio/mixer-state", description = "Reads the current device, statistics and mixer buses.")]
internal sealed class MixerStateQuery(AudioInspectionModule audio) : EditorQuery<MixerState>
{
    /// <inheritdoc/>
    protected override MixerState Capture(EditorQueryContext context)
        => audio.CaptureMixerState() is { } state
           ? new MixerState(state.device, state.statistics, state.buses, audio.mixerAuditionStatus)
           : throw new InvalidOperationException("Audio is unavailable.");
}

internal sealed record MixerState(
    AudioDeviceState device,
    AudioStatistics statistics,
    IReadOnlyList<AudioMixerBusState> buses,
    string? status
);

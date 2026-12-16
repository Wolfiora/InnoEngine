using System;
using System.Collections.Generic;
using System.IO;
using Inno.Audio;

namespace Inno.Editor.ScriptExecution;

/// <summary>
/// Encodes bounded audition state without transferring process-owned handles or PCM.
/// </summary>
public sealed class EditorAuditionState
{
    private const int BUS_LIMIT = 32;
    private const int ID_LIMIT = 64;

    /// <summary>
    /// Writes the current worker state.
    /// </summary>
    /// <param name="accepted">
    /// Whether the operation was admitted.
    /// </param>
    /// <param name="playback">
    /// The current voice lifecycle state.
    /// </param>
    /// <param name="audio">
    /// The device, counters, and bus state.
    /// </param>
    /// <param name="blocker">
    /// The reason a clip was rejected, if any.
    /// </param>
    /// <returns>
    /// The detached wire response.
    /// </returns>
    public byte[] Write(
        bool accepted,
        AudioPlaybackState playback,
        (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses) audio,
        string? blocker
    ) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(accepted);
        writer.Write((byte)playback);
        writer.Write((byte)audio.device);
        string reason = blocker ?? string.Empty;
        writer.Write(reason[..Math.Min(reason.Length, 256)]);
        writer.Write(audio.statistics.activeVoices);
        writer.Write(audio.statistics.loadedClips);
        writer.Write(audio.statistics.decodedBytes);
        writer.Write(audio.statistics.stolenVoiceCount);
        writer.Write(audio.statistics.processorUnderrunFrames);
        string failure = audio.statistics.lastProcessorFailure ?? string.Empty;
        writer.Write(failure[..Math.Min(failure.Length, 256)]);
        int count = Math.Min(audio.buses.Count, BUS_LIMIT);
        writer.Write((byte)count);
        for (int index = 0; index < count; index++)
        {
            AudioMixerBusState bus = audio.buses[index];
            WriteID(bus.id.value);
            WriteID(bus.parent?.value ?? string.Empty);
            writer.Write(bus.volume);
            writer.Write(bus.muted);
            writer.Write(bus.paused);
        }
        writer.Flush();
        return stream.ToArray();

        void WriteID(string id) => writer.Write(id[..Math.Min(id.Length, ID_LIMIT)]);
    }

    /// <summary>
    /// Reads a detached worker snapshot.
    /// </summary>
    /// <param name="reply">
    /// The bounded response frame.
    /// </param>
    /// <returns>
    /// The admission result, voice state, and mixer snapshot.
    /// </returns>
    public (
        bool accepted,
        AudioPlaybackState state,
        (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses) mixer,
        string? blocker
    ) Read(ReadOnlyMemory<byte> reply)
    {
        using var stream = new MemoryStream(reply.ToArray(), writable: false);
        using var reader = new BinaryReader(stream);
        bool accepted = reader.ReadBoolean();
        AudioPlaybackState state = (AudioPlaybackState)reader.ReadByte();
        AudioDeviceState device = (AudioDeviceState)reader.ReadByte();
        string blocker = reader.ReadString();
        int voices = reader.ReadInt32();
        int clips = reader.ReadInt32();
        long decoded = reader.ReadInt64();
        long stolen = reader.ReadInt64();
        long underruns = reader.ReadInt64();
        string failure = reader.ReadString();
        int count = reader.ReadByte();
        if (!Enum.IsDefined(state) || !Enum.IsDefined(device) || voices < 0 || clips < 0 || decoded < 0
            || stolen < 0 || underruns < 0 || count > BUS_LIMIT || blocker.Length > 256 || failure.Length > 256
        ) {
            throw new InvalidDataException("Invalid audition state.");
        }
        var buses = new AudioMixerBusState[count];
        for (int index = 0; index < count; index++)
        {
            string id = reader.ReadString();
            string parent = reader.ReadString();
            float volume = reader.ReadSingle();
            if (id.Length > ID_LIMIT || parent.Length > ID_LIMIT || string.IsNullOrWhiteSpace(id)
                || !float.IsFinite(volume) || volume < 0
            ) {
                throw new InvalidDataException("Invalid audition bus state.");
            }
            buses[index] = new AudioMixerBusState(
                new AudioBusID(id),
                parent.Length == 0 ? null : new AudioBusID(parent),
                volume,
                reader.ReadBoolean(),
                reader.ReadBoolean()
            );
        }
        if (stream.Position != stream.Length)
        {
            throw new InvalidDataException("Unexpected audition state data.");
        }
        var statistics = new AudioStatistics(voices, clips, decoded, stolen)
        {
            processorUnderrunFrames = underruns,
            lastProcessorFailure = failure.Length == 0 ? null : failure
        };
        return (accepted, state, (device, statistics, buses),
            blocker.Length == 0 ? null : blocker);
    }
}

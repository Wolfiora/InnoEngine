using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Inno.Audio;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Native.MiniAudio;

namespace Inno.Adapter.Audio.MiniAudio;

/// <summary>
/// Implements the backend-neutral audio device contract with a private MiniAudio engine and node graph.
/// </summary>
public sealed unsafe partial class MiniAudioDevice :
    AudioDevice,
    IAudioDevice,
    IAudioBlockProcessorDevice,
    IAudioStreamClipDevice,
    IAudioOfflineRenderer
{
    private const uint PROCESS_BLOCK_FRAMES = 4096;

    private readonly MiniAudioNativeModule m_module;
    private readonly MiniAudioContext m_api;
    private readonly Dictionary<ulong, BusRecord> m_buses = [];
    private readonly Dictionary<ulong, AudioClipDescriptor> m_clips = [];
    private readonly MiniAudioEncodedArtifactCache m_encodedArtifacts = new();
    private readonly Dictionary<ulong, MiniAudioClipSourceLease> m_clipPreparations = [];
    private readonly HashSet<ulong> m_failedClips = [];
    private readonly Dictionary<ulong, nint> m_clipSources = [];
    private readonly Queue<AudioDeviceCompletion> m_completions = [];
    private readonly Dictionary<ulong, uint> m_listeners = [];
    private readonly Dictionary<ulong, VoiceRecord> m_voices = [];
    private readonly MiniAudioDeviceOptions m_options;
    private readonly MaEngine* m_engine;
    private readonly float* m_processBuffer;

    private AudioDeviceState m_state;
    private double m_pendingProcessFrames;
    private ulong m_nextIdentity = 1;
    private bool m_engineInitialized;
    private bool m_pumpingEffects;
    private int m_bufferedEffects;
    private long m_retiredUnderruns;
    private string? m_lastProcessorFailure;

    /// <summary>
    /// Creates a MiniAudio device using the default operating-system output device.
    /// </summary>
    public MiniAudioDevice()
        : this(new MiniAudioDeviceOptions()) {}

    /// <summary>
    /// Creates one MiniAudio backend generation with explicit output and headless settings.
    /// </summary>
    /// <param name="options">
    /// Device graph and operating-system output settings.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the native engine cannot be initialized with the requested settings.
    /// </exception>
    public MiniAudioDevice(MiniAudioDeviceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        m_options = (options).Validate();
        this.generation = checked((uint)IdentityDomainManager.instance.Allocate().value);
        m_state = AudioDeviceState.Initializing;
        m_module = new MiniAudioNativeModule();
        m_api = m_module.context;
        try
        {
            m_engine = (MaEngine*)NativeMemory.AllocZeroed((nuint)sizeof(MaEngine));
            MaEngineConfig config = m_api.EngineConfigInit();
            config.Channels = checked((uint)m_options.channels);
            config.SampleRate = checked((uint)m_options.sampleRate);
            config.ListenerCount = checked((uint)m_options.listenerCount);
            config.NoDevice = m_options.noDevice ? 1u : 0u;
            MaResult result = m_api.Raw.EngineInit(&config, m_engine);
            if (result != MaResult.MA_SUCCESS)
            {
                throw new InvalidOperationException($"MiniAudio engine initialization failed with result '{result}'.");
            }

            m_engineInitialized = true;
            int actualSampleRate = checked((int)m_api.Raw.EngineGetSampleRate(m_engine));
            this.capabilities = new AudioCapabilities(true, true, true, m_options.listenerCount, actualSampleRate)
            {
                supportsExternalDecoders = true,
                externalProcessorBufferFrames = MiniAudioBufferedProcessor.CAPACITY
            };
            if (m_options.noDevice)
            {
                m_processBuffer = (float*)NativeMemory.AllocZeroed(
                    checked((nuint)(PROCESS_BLOCK_FRAMES * (uint)m_options.channels * sizeof(float)))
                );
                m_state = AudioDeviceState.Offline;
            }
            else
            {
                m_state = AudioDeviceState.Ready;
            }
        }
        catch
        {
            if (m_engineInitialized)
            {
                m_api.Raw.EngineUninit(m_engine);
            }
            NativeMemory.Free(m_engine);
            m_module.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets MiniAudio capabilities for this immutable device generation.
    /// </summary>
    public AudioCapabilities capabilities { get; }

    /// <summary>
    /// Gets the non-zero generation encoded into every handle created by this device.
    /// </summary>
    public uint generation { get; }

    /// <summary>
    /// Gets current native output availability without exposing a MiniAudio device type.
    /// </summary>
    public AudioDeviceState state => m_state;

    /// <summary>
    /// Gets the monotonic MiniAudio engine clock in seconds.
    /// </summary>
    public double dspTime
        => m_engineInitialized
           ? m_api.Raw.EngineGetTimeInPcmFrames(m_engine) / (double)capabilities.sampleRate
           : 0d;

    /// <summary>
    /// Gets current native resource counts and approximate decoded storage.
    /// </summary>
    public AudioStatistics statistics
        => new(m_voices.Count, m_clips.Count, GetDecodedByteLength(), 0)
    {
        processorUnderrunFrames = m_retiredUnderruns + m_buses.Values.Sum(static bus =>
            bus.processors.Sum(static processor => processor.buffered?.underrunFrames ?? 0)),
        lastProcessorFailure = m_lastProcessorFailure
    };

    /// <summary>
    /// Releases all sounds, buses, processor nodes, listeners, and the native engine in dependency order.
    /// </summary>
    /// <exception cref="Inno.Core.Execution.RetirementPendingException">
    /// Canceled encoded preparation still owns a source reader. The owner must retain this device
    /// and retry disposal at its retirement safe point until preparation drains.
    /// </exception>
    public void Dispose()
    {
        if (m_state == AudioDeviceState.Disposed)
        {
            return;
        }

        EnsureOutsideEffect();
        foreach ((ulong id, VoiceRecord voice) in m_voices.ToArray())
        {
            ReleaseVoice(voice);
            m_voices.Remove(id);
        }
        m_voices.Clear();
        DrainDecoders(requireCompletion: true);

        m_encodedArtifacts.CancelPreparation();
        foreach (ulong identity in m_clips.Keys.ToArray())
        {
            ReleaseClipSource(identity);
            m_clips.Remove(identity);
        }
        m_encodedArtifacts.Dispose();

        foreach ((ulong id, BusRecord bus) in m_buses.OrderByDescending(static pair => pair.Value.depth).ToArray())
        {
            ReleaseBus(bus);
            m_buses.Remove(id);
        }
        m_buses.Clear();

        if (m_engineInitialized)
        {
            m_api.Raw.EngineUninit(m_engine);
            m_engineInitialized = false;
        }
        NativeMemory.Free(m_processBuffer);
        NativeMemory.Free(m_engine);
        m_state = AudioDeviceState.Disposed;
        m_module.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public bool AddBlockProcessor(
        AudioBusHandle bus,
        AudioProcessorConfiguration configuration,
        AudioBlockProcessor processor
    ) {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(processor);
        EnsureOutsideEffect();
        if (!TryGetBus(bus, out _, out BusRecord record)) return false;
        var buffered = new MiniAudioBufferedProcessor(
            m_api,
            m_api.Raw.EngineGetNodeGraph(m_engine),
            m_options.channels,
            capabilities.sampleRate,
            configuration
        );
        try
        {
            if (!buffered.Attach(record.tail, record.target, m_api.Raw.EngineGetTimeInPcmFrames(m_engine), processor))
            {
                buffered.Dispose();
                return false;
            }
            record.processors.Add(new NativeProcessor(buffered.output, false, buffered));
            record.tail = buffered.output;
            m_bufferedEffects++;
            return true;
        }
        catch
        {
            buffered.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Renders interleaved output from the active mixer into a caller-owned buffer on a device-free engine.
    /// </summary>
    /// <param name="samples">
    /// A writable buffer containing a whole number of output frames.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Hardware playback owns the graph, or the renderer failed to produce the requested frames.
    /// </exception>
    public void RenderOffline(Span<float> samples)
    {
        EnsureActive();
        EnsureOutsideEffect();
        if (!m_options.noDevice) throw new InvalidOperationException("Hardware playback owns the active render graph.");
        if (samples.Length % m_options.channels != 0)
        {
            throw new ArgumentException("The buffer must hold complete audio frames.", nameof(samples));
        }
        while (!samples.IsEmpty)
        {
            uint count = Math.Min((uint)(samples.Length / m_options.channels), PROCESS_BLOCK_FRAMES);
            PumpEffects(count);
            ulong read = 0;
            fixed (float* destination = samples)
            {
                if (m_api.Raw.EngineReadPcmFrames(m_engine, destination, count, &read) != MaResult.MA_SUCCESS || read != count)
                {
                    throw new InvalidOperationException("The offline graph could not render the requested frames.");
                }
            }
            samples = samples[((int)count * m_options.channels)..];
        }
    }

    AudioClipHandle IAudioDevice.CreateClip(
        AudioClipDescriptor descriptor,
        IAudioClipSource source
    ) {
        EnsureActive();
        ArgumentNullException.ThrowIfNull(source);
        if (m_clips.Count >= m_options.limits.clips)
        {
            return default;
        }
        if (!descriptor.codec.isValid || descriptor.channels <= 0 || descriptor.sampleRate <= 0
            || descriptor.encodedByteLength != source.length || !Enum.IsDefined(descriptor.loadMode)
        ) {
            throw new ArgumentException("An audio descriptor must match its immutable source.", nameof(descriptor));
        }
        MiniAudioClipSourceLease lease = m_encodedArtifacts.Acquire(source);
        ulong identity = m_nextIdentity++;
        m_clips.Add(identity, descriptor);
        m_clipPreparations.Add(identity, lease);
        return CreateClipHandle(identity, generation);
    }

    AudioClipState IAudioDevice.GetClipState(AudioClipHandle clip)
    {
        DeviceHandleIdentity identity = GetHandleIdentity(clip);
        if (identity.generation != generation || !m_clips.ContainsKey(identity.value))
        {
            return AudioClipState.Failed;
        }
        if (m_streamClips.TryGetValue(identity.value, out StreamClip? streamed))
        {
            if (m_failedClips.Contains(identity.value)) return AudioClipState.Failed;
            try
            {
                return streamed.Prepare() ? AudioClipState.Ready : AudioClipState.Preparing;
            }
            catch (Exception failure) when (new RetirementFailure(failure).FindPending() is null)
            {
                m_failedClips.Add(identity.value);
                return AudioClipState.Failed;
            }
        }
        if (!PrepareNativeClip(identity.value))
        {
            return m_failedClips.Contains(identity.value) ? AudioClipState.Failed : AudioClipState.Preparing;
        }
        nint pointer = m_clipSources[identity.value];
        return m_api.Raw.ResourceManagerDataSourceResult((MaResourceManagerDataSource*)pointer) switch
        {
            MaResult.MA_SUCCESS => AudioClipState.Ready,
            MaResult.MA_BUSY => AudioClipState.Preparing,
            _ => AudioClipState.Failed
        };
    }

    bool IAudioDevice.DestroyClip(AudioClipHandle clip)
    {
        EnsureActive();
        DeviceHandleIdentity identity = GetHandleIdentity(clip);
        if (identity.generation != generation
            || m_voices.Values.Any(voice => voice.clipIdentity == identity.value)
        ) {
            return false;
        }
        if (!m_clips.ContainsKey(identity.value))
        {
            return false;
        }
        ReleaseClipSource(identity.value);
        m_clips.Remove(identity.value);
        return true;
    }

    AudioDeviceVoiceHandle IAudioDevice.Play(
        AudioClipHandle clip,
        AudioBusHandle bus,
        AudioPlayOptions options,
        double? scheduledDspTime
    ) {
        EnsureActive();
        if (m_voices.Count + m_completions.Count + m_retiringDecoders.Count >= m_options.limits.voices)
        {
            return default;
        }
        if (!options.bus.isValid)
        {
            return default;
        }
        DeviceHandleIdentity clipIdentity = GetHandleIdentity(clip);
        DeviceHandleIdentity busIdentity = GetHandleIdentity(bus);
        if (clipIdentity.generation != generation || !m_clips.TryGetValue(clipIdentity.value, out AudioClipDescriptor descriptor))
        {
            return default;
        }
        bool streamed = m_streamClips.TryGetValue(clipIdentity.value, out StreamClip? streamClip);
        if (!streamed && !PrepareNativeClip(clipIdentity.value))
        {
            return default;
        }
        if (busIdentity.generation != generation || !m_buses.TryGetValue(busIdentity.value, out BusRecord? busRecord))
        {
            return default;
        }
        if (scheduledDspTime is double startTime
            && (double.IsNaN(startTime) || double.IsInfinity(startTime) || startTime < 0d)
        ) {
            return default;
        }

        MiniAudioDecoderBuffer? stream = streamed ? streamClip!.Take() : null;
        if (options.loop && stream is not null && !stream.canSeek)
        {
            RetireDecoder(stream);
            return default;
        }
        MaSound* sound = (MaSound*)NativeMemory.AllocZeroed((nuint)sizeof(MaSound));
        MaSound* soundPointer = sound;
        MaResult initialization;
        try
        {
            initialization = stream is null
                             ? InitEncodedSound(clipIdentity, descriptor, busRecord, sound)
                             : m_api.Raw.SoundInitFromDataSource(m_engine, stream.source, 0, busRecord.group, sound);
        }
        catch
        {
            NativeMemory.Free(sound);
            if (stream is not null) RetireDecoder(stream);
            throw;
        }
        if (initialization != MaResult.MA_SUCCESS)
        {
            NativeMemory.Free(sound);
            if (stream is not null) RetireDecoder(stream);
            return default;
        }

        bool admitted = false;
        try
        {
            ApplyVoiceParameters(soundPointer, new AudioVoiceParameters(options.volume, options.pitch, options.pan, options.spatial));
            m_api.Raw.SoundSetLooping(soundPointer, options.loop ? 1u : 0u);
            AudioPlaybackState playbackState = AudioPlaybackState.Playing;
            if (scheduledDspTime is double scheduled && scheduled > dspTime)
            {
                m_api.Raw.SoundSetStartTimeInPcmFrames(
                    soundPointer,
                    checked((ulong)Math.Round(scheduled * capabilities.sampleRate))
                );
                playbackState = AudioPlaybackState.Scheduled;
            }

            bool deferred = stream is { ready: false };
            MaResult startResult = deferred ? MaResult.MA_SUCCESS : m_api.Raw.SoundStart(soundPointer);
            if (startResult != MaResult.MA_SUCCESS)
            {
                return default;
            }

            ulong identity = m_nextIdentity++;
            m_voices.Add(identity, new VoiceRecord(clipIdentity.value, busRecord, sound, playbackState, scheduledDspTime, stream, options)
            {
                startPending = deferred
            });
            admitted = true;
            return CreateVoiceHandle(identity, generation);
        }
        finally
        {
            if (!admitted)
            {
                m_api.Raw.SoundUninit(soundPointer);
                NativeMemory.Free(sound);
                if (stream is not null) RetireDecoder(stream);
            }
        }
    }

    bool IAudioDevice.Stop(AudioDeviceVoiceHandle voice)
    {
        EnsureOutsideEffect();
        if (!TryGetVoice(voice, out ulong identity, out VoiceRecord record))
        {
            return false;
        }
        m_api.Raw.SoundStop(record.sound);
        CompleteVoice(identity, record, AudioCompletionReason.Stopped);
        return true;
    }

    bool IAudioDevice.Pause(AudioDeviceVoiceHandle voice)
    {
        if (!TryGetVoice(voice, out _, out VoiceRecord record) || record.state == AudioPlaybackState.Paused)
        {
            return false;
        }
        if (m_api.Raw.SoundStop(record.sound) != MaResult.MA_SUCCESS)
        {
            return false;
        }
        record.state = AudioPlaybackState.Paused;
        return true;
    }

    bool IAudioDevice.Resume(AudioDeviceVoiceHandle voice)
    {
        if (!TryGetVoice(voice, out _, out VoiceRecord record) || record.state != AudioPlaybackState.Paused)
        {
            return false;
        }
        if (!record.startPending && m_api.Raw.SoundStart(record.sound) != MaResult.MA_SUCCESS)
        {
            return false;
        }
        record.state = record.scheduledDspTime is double scheduled && scheduled > dspTime
                       ? AudioPlaybackState.Scheduled
                       : AudioPlaybackState.Playing;
        return true;
    }

    bool IAudioDevice.Seek(
        AudioDeviceVoiceHandle voice,
        TimeSpan position
    ) {
        EnsureOutsideEffect();
        if (position < TimeSpan.Zero || !TryGetVoice(voice, out _, out VoiceRecord record))
        {
            return false;
        }
        ulong frame = checked((ulong)Math.Round(position.TotalSeconds * m_clips[record.clipIdentity].sampleRate));
        if (record.stream is not null) return SeekStream(record, checked((long)frame));
        return m_api.Raw.SoundSeekToPcmFrame(record.sound, frame) == MaResult.MA_SUCCESS;
    }

    bool IAudioDevice.SetVoiceParameters(
        AudioDeviceVoiceHandle voice,
        AudioVoiceParameters parameters
    ) {
        if (parameters.pitch <= 0f)
        {
            return false;
        }
        if (!TryGetVoice(voice, out _, out VoiceRecord record))
        {
            return false;
        }
        ApplyVoiceParameters(record.sound, parameters);
        record.parameters = parameters;
        return true;
    }

    bool IAudioDevice.TryGetVoiceState(
        AudioDeviceVoiceHandle voice,
        out AudioPlaybackState playbackState
    ) {
        if (TryGetVoice(voice, out _, out VoiceRecord record))
        {
            MaResult preparation = record.stream is null
                                   ? m_api.Raw.ResourceManagerDataSourceResult(record.sound->PResourceManagerDataSource)
                                   : MaResult.MA_SUCCESS;
            playbackState = preparation == MaResult.MA_BUSY || record.startPending && record.state != AudioPlaybackState.Paused
                            ? AudioPlaybackState.Preparing
                            : record.state;
            return true;
        }
        playbackState = AudioPlaybackState.Invalid;
        return false;
    }

    AudioBusHandle IAudioDevice.CreateBus(
        AudioBusID id,
        AudioBusHandle parent
    ) {
        EnsureActive();
        if (!id.isValid || m_buses.Count >= m_options.limits.buses)
        {
            return default;
        }

        BusRecord? parentRecord = null;
        if (parent.isValid)
        {
            DeviceHandleIdentity parentIdentity = GetHandleIdentity(parent);
            if (parentIdentity.generation != generation || !m_buses.TryGetValue(parentIdentity.value, out parentRecord))
            {
                return default;
            }
        }
        else if (id != new AudioBusID(AudioBusID.MASTER_ID))
        {
            return default;
        }

        MaSound* group = (MaSound*)NativeMemory.AllocZeroed((nuint)sizeof(MaSound));
        MaResult result = m_api.Raw.SoundGroupInit(
            m_engine,
            0,
            parentRecord is null ? null : parentRecord.group,
            group
        );
        if (result != MaResult.MA_SUCCESS)
        {
            NativeMemory.Free(group);
            return default;
        }

        ulong identity = m_nextIdentity++;
        void* target = parentRecord is null
                       ? m_api.Raw.EngineGetEndpoint(m_engine)
                       : parentRecord.group;
        m_buses.Add(identity, new BusRecord(id, parentRecord, group, target));
        return CreateBusHandle(identity, generation);
    }

    bool IAudioDevice.DestroyBus(AudioBusHandle bus)
    {
        EnsureActive();
        if (!TryGetBus(bus, out ulong identity, out BusRecord record))
        {
            return false;
        }
        if (m_buses.Values.Any(candidate => candidate.parent == record)
            || m_voices.Values.Any(voice => voice.bus == record)
        ) {
            return false;
        }
        EnsureOutsideEffect();
        ReleaseBus(record);
        m_buses.Remove(identity);
        return true;
    }

    bool IAudioDevice.SetBusVolume(
        AudioBusHandle bus,
        float volume
    ) {
        if (!float.IsFinite(volume) || volume < 0f || !TryGetBus(bus, out _, out BusRecord record))
        {
            return false;
        }
        record.volume = volume;
        ApplyBusVolume(record);
        return true;
    }

    bool IAudioDevice.SetBusMuted(
        AudioBusHandle bus,
        bool muted
    ) {
        if (!TryGetBus(bus, out _, out BusRecord record))
        {
            return false;
        }
        record.muted = muted;
        ApplyBusVolume(record);
        return true;
    }

    bool IAudioDevice.SetBusPaused(
        AudioBusHandle bus,
        bool paused
    ) {
        if (!TryGetBus(bus, out _, out BusRecord record))
        {
            return false;
        }
        if (record.paused == paused)
        {
            return true;
        }
        MaResult result = paused
                          ? m_api.Raw.SoundGroupStop(record.group)
                          : m_api.Raw.SoundGroupStart(record.group);
        if (result != MaResult.MA_SUCCESS)
        {
            return false;
        }
        record.paused = paused;
        return true;
    }

    bool IAudioDevice.AddBusProcessor(
        AudioBusHandle bus,
        AudioProcessorConfiguration processor
    ) {
        EnsureOutsideEffect();
        ArgumentNullException.ThrowIfNull(processor);
        if (!TryGetBus(bus, out _, out BusRecord record))
        {
            return false;
        }
        NativeProcessor? nativeProcessor = CreateProcessor(processor);
        if (nativeProcessor is null)
        {
            return false;
        }

        if (m_api.Raw.NodeDetachOutputBus(record.tail, 0) != MaResult.MA_SUCCESS
            || m_api.Raw.NodeAttachOutputBus(record.tail, 0, nativeProcessor.node, 0) != MaResult.MA_SUCCESS
            || m_api.Raw.NodeAttachOutputBus(nativeProcessor.node, 0, record.target, 0) != MaResult.MA_SUCCESS
        ) {
            m_api.Raw.NodeDetachOutputBus(record.tail, 0);
            m_api.Raw.NodeDetachOutputBus(nativeProcessor.node, 0);
            m_api.Raw.NodeAttachOutputBus(record.tail, 0, record.target, 0);
            ReleaseProcessor(nativeProcessor);
            return false;
        }

        record.processors.Add(nativeProcessor);
        record.tail = nativeProcessor.node;
        return true;
    }

    AudioListenerHandle IAudioDevice.CreateListener(AudioListenerState state)
    {
        EnsureActive();
        if (m_listeners.Count >= capabilities.maxListeners)
        {
            return default;
        }
        uint listenerIndex = Enumerable.Range(0, capabilities.maxListeners)
            .Select(static index => checked((uint)index))
            .First(index => !m_listeners.ContainsValue(index));
        ulong identity = m_nextIdentity++;
        m_listeners.Add(identity, listenerIndex);
        ApplyListener(listenerIndex, state, true);
        return CreateListenerHandle(identity, generation);
    }

    bool IAudioDevice.SetListener(
        AudioListenerHandle listener,
        AudioListenerState state
    ) {
        DeviceHandleIdentity identity = GetHandleIdentity(listener);
        if (identity.generation != generation || !m_listeners.TryGetValue(identity.value, out uint listenerIndex))
        {
            return false;
        }
        ApplyListener(listenerIndex, state, true);
        return true;
    }

    bool IAudioDevice.DestroyListener(AudioListenerHandle listener)
    {
        DeviceHandleIdentity identity = GetHandleIdentity(listener);
        if (identity.generation != generation || !m_listeners.Remove(identity.value, out uint listenerIndex))
        {
            return false;
        }
        m_api.Raw.EngineListenerSetEnabled(m_engine, listenerIndex, 0);
        return true;
    }

    void IAudioDevice.Update(float deltaTime)
    {
        if (deltaTime < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }
        EnsureActive();
        DrainDecoders(requireCompletion: false);
        foreach (ulong identity in m_clips.Keys)
        {
            _ = PrepareNativeClip(identity);
        }
        if (m_options.noDevice)
        {
            ProcessHeadlessFrames(deltaTime);
        }
        else
        {
            PumpEffects(PROCESS_BLOCK_FRAMES);
            UpdateOutputDeviceState();
        }

        if (m_state == AudioDeviceState.Lost)
        {
            return;
        }

        double currentTime = dspTime;
        foreach ((ulong identity, VoiceRecord record) in m_voices.ToArray())
        {
            MaResult preparation = record.stream is null
                                   ? m_api.Raw.ResourceManagerDataSourceResult(record.sound->PResourceManagerDataSource)
                                   : MaResult.MA_SUCCESS;
            if (preparation == MaResult.MA_BUSY)
            {
                continue;
            }
            if (preparation != MaResult.MA_SUCCESS)
            {
                CompleteVoice(identity, record, AudioCompletionReason.DecodeFailed);
                continue;
            }
            if (record.state == AudioPlaybackState.Scheduled
                && record.scheduledDspTime is double scheduled && scheduled <= currentTime
            ) {
                record.state = AudioPlaybackState.Playing;
            }
            if (record.stream?.drained ?? (m_api.Raw.SoundAtEnd(record.sound) != 0))
            {
                CompleteVoice(identity, record, AudioCompletionReason.NaturalEnd);
            }
        }
    }

    bool IAudioDevice.TryDequeueCompletion(out AudioDeviceCompletion completion)
        => m_completions.TryDequeue(out completion);

    private MaResult InitEncodedSound(
        DeviceHandleIdentity clipIdentity,
        AudioClipDescriptor descriptor,
        BusRecord busRecord,
        MaSound* sound
    ) {
        string path = m_clipPreparations[clipIdentity.value].preparation.path;
        int pathByteCount = Encoding.UTF8.GetByteCount(path);
        Span<byte> pathBytes = pathByteCount < 1024
                               ? stackalloc byte[1024]
                               : new byte[checked(pathByteCount + 1)];
        Encoding.UTF8.GetBytes(path, pathBytes);
        pathBytes[pathByteCount] = 0;
        uint flags = descriptor.loadMode == AudioClipLoadMode.Stream
                     ? (uint)MaSoundFlags.MA_SOUND_FLAG_STREAM
                     : (uint)MaSoundFlags.MA_SOUND_FLAG_DECODE;
        flags |= (uint)MaSoundFlags.MA_SOUND_FLAG_ASYNC;
        fixed (byte* pathPointer = pathBytes)
        {
            return m_api.Raw.SoundInitFromFile(m_engine, (sbyte*)pathPointer, flags, busRecord.group, null, sound);
        }
    }

    private bool PrepareNativeClip(ulong identity)
    {
        if (m_streamClips.ContainsKey(identity) || m_clipSources.ContainsKey(identity))
        {
            return true;
        }
        if (m_failedClips.Contains(identity))
        {
            return false;
        }
        MiniAudioClipPreparation preparation = m_clipPreparations[identity].preparation;
        if (!preparation.completion.IsCompletedSuccessfully)
        {
            if (preparation.completion.IsCompleted)
            {
                _ = preparation.completion.Exception;
                m_failedClips.Add(identity);
            }
            return false;
        }
        AudioClipDescriptor descriptor = m_clips[identity];
        MaResourceManagerDataSource* source = (MaResourceManagerDataSource*)NativeMemory.AllocZeroed(
            (nuint)sizeof(MaResourceManagerDataSource)
        );
        uint flags = (uint)(MaResourceManagerDataSourceFlags.MA_RESOURCE_MANAGER_DATA_SOURCE_FLAG_ASYNC
                            | (descriptor.loadMode == AudioClipLoadMode.Stream
                               ? MaResourceManagerDataSourceFlags.MA_RESOURCE_MANAGER_DATA_SOURCE_FLAG_STREAM
                               : MaResourceManagerDataSourceFlags.MA_RESOURCE_MANAGER_DATA_SOURCE_FLAG_DECODE));
        MaResult result;
        try
        {
            int pathByteCount = Encoding.UTF8.GetByteCount(preparation.path);
            Span<byte> pathBytes = pathByteCount < 1024
                                   ? stackalloc byte[1024]
                                   : new byte[checked(pathByteCount + 1)];
            Encoding.UTF8.GetBytes(preparation.path, pathBytes);
            pathBytes[pathByteCount] = 0;
            fixed (byte* pathPointer = pathBytes)
            {
                // The resource manager copies the path before scheduling asynchronous IO.
                result = m_api.Raw.ResourceManagerDataSourceInit(
                    m_api.Raw.EngineGetResourceManager(m_engine),
                    (sbyte*)pathPointer,
                    flags,
                    null,
                    source
                );
            }
        }
        catch
        {
            NativeMemory.Free(source);
            throw;
        }
        if (result != MaResult.MA_SUCCESS)
        {
            NativeMemory.Free(source);
            m_failedClips.Add(identity);
            return false;
        }
        m_clipSources.Add(identity, (nint)source);
        return true;
    }

    private void ReleaseClipSource(ulong identity)
    {
        if (m_streamClips.TryGetValue(identity, out StreamClip? streamClip))
        {
            streamClip.Dispose();
            m_streamClips.Remove(identity);
        }
        if (m_clipSources.TryGetValue(identity, out nint pointer))
        {
            m_api.Raw.ResourceManagerDataSourceUninit((MaResourceManagerDataSource*)pointer);
            m_clipSources.Remove(identity);
            NativeMemory.Free((void*)pointer);
        }
        if (m_clipPreparations.TryGetValue(identity, out MiniAudioClipSourceLease? preparation))
        {
            preparation.Dispose();
            m_clipPreparations.Remove(identity);
        }
        m_failedClips.Remove(identity);
    }

    private void ApplyListener(
        uint index,
        AudioListenerState state,
        bool enabled
    ) {
        MaEngine* engine = m_engine;
        m_api.Raw.EngineListenerSetPosition(engine, index, state.position.x, state.position.y, state.position.z);
        m_api.Raw.EngineListenerSetDirection(engine, index, state.direction.x, state.direction.y, state.direction.z);
        m_api.Raw.EngineListenerSetWorldUp(engine, index, state.up.x, state.up.y, state.up.z);
        m_api.Raw.EngineListenerSetVelocity(engine, index, state.velocity.x, state.velocity.y, state.velocity.z);
        m_api.Raw.EngineListenerSetEnabled(engine, index, enabled ? 1u : 0u);
    }

    private void ApplyBusVolume(BusRecord bus) => m_api.Raw.SoundGroupSetVolume(bus.group, bus.muted ? 0f : bus.volume);

    private NativeProcessor? CreateProcessor(AudioProcessorConfiguration processor)
    {
        if (processor.id == new AudioProcessorID(AudioProcessorID.DELAY_ID))
        {
            float delayMilliseconds = Math.Max(
                0f,
                GetParameter(processor, new AudioParameterID(AudioParameterID.DELAY_MILLISECONDS_ID), 250f)
            );
            float decay = Math.Clamp(GetParameter(processor, new AudioParameterID(AudioParameterID.DECAY_ID), 0.35f), 0f, 1f);
            uint delayFrames = checked((uint)Math.Round(delayMilliseconds * capabilities.sampleRate / 1000d));
            MaDelayNode* node = (MaDelayNode*)NativeMemory.AllocZeroed((nuint)sizeof(MaDelayNode));
            MaDelayNodeConfig config = m_api.DelayNodeConfigInit(
                checked((uint)m_options.channels),
                checked((uint)capabilities.sampleRate),
                delayFrames,
                decay
            );
            MaResult result = m_api.Raw.DelayNodeInit(m_api.Raw.EngineGetNodeGraph(m_engine), &config, null, node);
            if (result != MaResult.MA_SUCCESS)
            {
                NativeMemory.Free(node);
                return null;
            }
            return new NativeProcessor(node, true);
        }

        if (processor.id != new AudioProcessorID(AudioProcessorID.LOW_PASS_ID)
            && processor.id != new AudioProcessorID(AudioProcessorID.HIGH_PASS_ID)
            && processor.id != new AudioProcessorID(AudioProcessorID.BAND_PASS_ID)
            && processor.id != new AudioProcessorID(AudioProcessorID.NOTCH_ID)
            && processor.id != new AudioProcessorID(AudioProcessorID.PEAK_ID)
            && processor.id != new AudioProcessorID(AudioProcessorID.LOW_SHELF_ID)
            && processor.id != new AudioProcessorID(AudioProcessorID.HIGH_SHELF_ID)
        ) {
            return null;
        }

        BiquadCoefficients coefficients = CreateBiquadCoefficients(processor);
        MaBiquadNode* biquad = (MaBiquadNode*)NativeMemory.AllocZeroed((nuint)sizeof(MaBiquadNode));
        MaBiquadNodeConfig biquadConfig = m_api.BiquadNodeConfigInit(
            checked((uint)m_options.channels),
            coefficients.b0,
            coefficients.b1,
            coefficients.b2,
            coefficients.a0,
            coefficients.a1,
            coefficients.a2
        );
        MaResult biquadResult = m_api.Raw.BiquadNodeInit(
            m_api.Raw.EngineGetNodeGraph(m_engine),
            &biquadConfig,
            null,
            biquad
        );
        if (biquadResult != MaResult.MA_SUCCESS)
        {
            NativeMemory.Free(biquad);
            return null;
        }
        return new NativeProcessor(biquad, false);
    }

    private BiquadCoefficients CreateBiquadCoefficients(AudioProcessorConfiguration processor)
    {
        double frequency = Math.Clamp(
            GetParameter(
                processor,
                new AudioParameterID(AudioParameterID.FREQUENCY_ID),
                processor.id == new AudioProcessorID(AudioProcessorID.LOW_PASS_ID) ? 20000f : 200f
            ),
            1f,
            capabilities.sampleRate * 0.499f
        );
        double quality = Math.Max(0.001, GetParameter(processor, new AudioParameterID(AudioParameterID.QUALITY_ID), 0.70710678f));
        double gain = GetParameter(processor, new AudioParameterID(AudioParameterID.GAIN_DECIBELS_ID), 0f);
        double shelfSlope = Math.Max(0.001, GetParameter(processor, new AudioParameterID(AudioParameterID.SHELF_SLOPE_ID), 1f));
        double omega = 2d * Math.PI * frequency / capabilities.sampleRate;
        double sine = Math.Sin(omega);
        double cosine = Math.Cos(omega);
        double alpha = sine / (2d * quality);

        if (processor.id == new AudioProcessorID(AudioProcessorID.LOW_PASS_ID))
        {
            return new((1d - cosine) / 2d, 1d - cosine, (1d - cosine) / 2d, 1d + alpha, -2d * cosine, 1d - alpha);
        }
        if (processor.id == new AudioProcessorID(AudioProcessorID.HIGH_PASS_ID))
        {
            return new((1d + cosine) / 2d, -(1d + cosine), (1d + cosine) / 2d, 1d + alpha, -2d * cosine, 1d - alpha);
        }
        if (processor.id == new AudioProcessorID(AudioProcessorID.BAND_PASS_ID))
        {
            return new(alpha, 0d, -alpha, 1d + alpha, -2d * cosine, 1d - alpha);
        }
        if (processor.id == new AudioProcessorID(AudioProcessorID.NOTCH_ID))
        {
            return new(1d, -2d * cosine, 1d, 1d + alpha, -2d * cosine, 1d - alpha);
        }

        double amplitude = Math.Pow(10d, gain / 40d);
        if (processor.id == new AudioProcessorID(AudioProcessorID.PEAK_ID))
        {
            return new(
                1d + alpha * amplitude,
                -2d * cosine,
                1d - alpha * amplitude,
                1d + alpha / amplitude,
                -2d * cosine,
                1d - alpha / amplitude
            );
        }

        double shelfAlpha = sine / 2d * Math.Sqrt((amplitude + 1d / amplitude) * (1d / shelfSlope - 1d) + 2d);
        double twoRootAAlpha = 2d * Math.Sqrt(amplitude) * shelfAlpha;
        if (processor.id == new AudioProcessorID(AudioProcessorID.LOW_SHELF_ID))
        {
            return new(
                amplitude * ((amplitude + 1d) - (amplitude - 1d) * cosine + twoRootAAlpha),
                2d * amplitude * ((amplitude - 1d) - (amplitude + 1d) * cosine),
                amplitude * ((amplitude + 1d) - (amplitude - 1d) * cosine - twoRootAAlpha),
                (amplitude + 1d) + (amplitude - 1d) * cosine + twoRootAAlpha,
                -2d * ((amplitude - 1d) + (amplitude + 1d) * cosine),
                (amplitude + 1d) + (amplitude - 1d) * cosine - twoRootAAlpha
            );
        }
        return new(
            amplitude * ((amplitude + 1d) + (amplitude - 1d) * cosine + twoRootAAlpha),
            -2d * amplitude * ((amplitude - 1d) + (amplitude + 1d) * cosine),
            amplitude * ((amplitude + 1d) + (amplitude - 1d) * cosine - twoRootAAlpha),
            (amplitude + 1d) - (amplitude - 1d) * cosine + twoRootAAlpha,
            2d * ((amplitude - 1d) - (amplitude + 1d) * cosine),
            (amplitude + 1d) - (amplitude - 1d) * cosine - twoRootAAlpha
        );
    }

    private void ProcessHeadlessFrames(float deltaTime)
    {
        m_pendingProcessFrames += deltaTime * capabilities.sampleRate;
        while (m_pendingProcessFrames >= 1d)
        {
            ulong requested = (ulong)Math.Min(Math.Floor(m_pendingProcessFrames), PROCESS_BLOCK_FRAMES);
            ulong read = 0;
            PumpEffects((uint)requested);
            MaResult result = m_api.Raw.EngineReadPcmFrames(m_engine, m_processBuffer, requested, &read);
            if (result != MaResult.MA_SUCCESS)
            {
                m_state = AudioDeviceState.Lost;
                foreach ((ulong identity, VoiceRecord voice) in m_voices.ToArray())
                {
                    CompleteVoice(identity, voice, AudioCompletionReason.DeviceLost);
                }
                return;
            }
            m_pendingProcessFrames -= read;
            if (read == 0)
            {
                return;
            }
        }
    }

    private void PumpEffects(uint requested)
    {
        if (m_bufferedEffects == 0 && m_streamClips.Count == 0) return;
        EnsureOutsideEffect();
        m_pumpingEffects = true;
        try
        {
            PumpStreams();
            foreach (BusRecord bus in m_buses.Values.OrderByDescending(static bus => bus.depth))
            {
                foreach (NativeProcessor processor in bus.processors)
                {
                    if (processor.buffered is { } buffered)
                    {
                        buffered.Pump(requested);
                        if (buffered.lastFailure is { } failure) m_lastProcessorFailure = failure;
                    }
                }
            }
        }
        finally
        {
            m_pumpingEffects = false;
        }
    }

    private void EnsureOutsideEffect()
    {
        if (m_pumpingEffects)
        {
            throw new InvalidOperationException("The audio graph cannot retire during block processing.");
        }
    }

    private void UpdateOutputDeviceState()
    {
        MaDevice* device = m_api.Raw.EngineGetDevice(m_engine);
        if (device is null)
        {
            m_state = AudioDeviceState.Lost;
            return;
        }
        MaDeviceState state = m_api.Raw.DeviceGetState(device);
        if (state is MaDeviceState.ma_device_state_started or MaDeviceState.ma_device_state_starting)
        {
            m_state = AudioDeviceState.Ready;
            return;
        }
        if (state == MaDeviceState.ma_device_state_stopped && m_api.Raw.EngineStart(m_engine) == MaResult.MA_SUCCESS)
        {
            m_state = AudioDeviceState.Ready;
            return;
        }
        m_state = AudioDeviceState.Lost;
        foreach ((ulong identity, VoiceRecord voice) in m_voices.ToArray())
        {
            CompleteVoice(identity, voice, AudioCompletionReason.DeviceLost);
        }
    }

    private bool TryGetVoice(
        AudioDeviceVoiceHandle handle,
        out ulong identity,
        out VoiceRecord record
    ) {
        DeviceHandleIdentity decoded = GetHandleIdentity(handle);
        identity = decoded.value;
        if (decoded.generation == generation && m_voices.TryGetValue(decoded.value, out VoiceRecord? found))
        {
            record = found;
            return true;
        }
        record = null!;
        return false;
    }

    private bool TryGetBus(
        AudioBusHandle handle,
        out ulong identity,
        out BusRecord record
    ) {
        DeviceHandleIdentity decoded = GetHandleIdentity(handle);
        identity = decoded.value;
        if (decoded.generation == generation && m_buses.TryGetValue(decoded.value, out BusRecord? found))
        {
            record = found;
            return true;
        }
        record = null!;
        return false;
    }

    private void CompleteVoice(
        ulong identity,
        VoiceRecord record,
        AudioCompletionReason reason
    ) {
        AudioDeviceVoiceHandle handle = CreateVoiceHandle(identity, generation);
        m_voices.Remove(identity);
        ReleaseVoice(record);
        m_completions.Enqueue(new AudioDeviceCompletion(handle, reason));
    }

    private void ReleaseBus(BusRecord bus)
    {
        while (bus.processors.Count != 0)
        {
            int last = bus.processors.Count - 1;
            try
            {
                ReleaseProcessor(bus.processors[last]);
            }
            catch (Exception exception) when (new RetirementFailure(exception).FindPending() is null)
            {
                bus.processors.RemoveAt(last);
                throw;
            }
            bus.processors.RemoveAt(last);
        }
        m_api.Raw.SoundGroupUninit(bus.group);
        NativeMemory.Free(bus.group);
    }

    private void EnsureActive()
    {
        ObjectDisposedException.ThrowIf(m_state == AudioDeviceState.Disposed, this);
        EnsureOutsideEffect();
    }

    private void ReleaseProcessor(NativeProcessor processor)
    {
        if (processor.buffered is { } buffered)
        {
            long underruns = buffered.underrunFrames;
            try
            {
                buffered.Dispose();
            }
            catch (Exception exception) when (new RetirementFailure(exception).FindPending() is null)
            {
                m_bufferedEffects--;
                m_retiredUnderruns += underruns;
                throw;
            }
            m_bufferedEffects--;
            m_retiredUnderruns += underruns;
            return;
        }
        if (processor.isDelay)
        {
            m_api.Raw.DelayNodeUninit((MaDelayNode*)processor.node, null);
        }
        else
        {
            m_api.Raw.BiquadNodeUninit((MaBiquadNode*)processor.node, null);
        }
        NativeMemory.Free(processor.node);
    }

    private void ReleaseVoice(VoiceRecord record)
    {
        if (record.sound != null)
        {
            m_api.Raw.SoundUninit(record.sound);
            NativeMemory.Free(record.sound);
            record.sound = null;
        }
        if (record.stream is { } stream)
        {
            record.stream = null;
            RetireDecoder(stream);
        }
    }

    private long GetDecodedByteLength()
    {
        long total = 0;
        foreach (AudioClipDescriptor descriptor in m_clips.Values)
        {
            if (descriptor.loadMode == AudioClipLoadMode.Decode)
            {
                total = checked(total + EstimateDecodedByteLength(descriptor));
            }
        }
        return total;
    }

    private long EstimateDecodedByteLength(AudioClipDescriptor descriptor)
    {
        try
        {
            long decoded = checked(descriptor.frameCount * descriptor.channels * sizeof(float));
            return Math.Max(descriptor.encodedByteLength, decoded);
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }

    private float GetParameter(
        AudioProcessorConfiguration processor,
        AudioParameterID id,
        float defaultValue
    ) {
        foreach (AudioProcessorParameter parameter in processor.parameters)
        {
            if (parameter.id == id)
            {
                return parameter.value;
            }
        }
        return defaultValue;
    }

    private MaAttenuationModel ToNativeDistanceModel(AudioDistanceModel model)
        => model switch
    {
        AudioDistanceModel.None => MaAttenuationModel.ma_attenuation_model_none,
        AudioDistanceModel.Inverse => MaAttenuationModel.ma_attenuation_model_inverse,
        AudioDistanceModel.Linear => MaAttenuationModel.ma_attenuation_model_linear,
        AudioDistanceModel.Exponential => MaAttenuationModel.ma_attenuation_model_exponential,
        _ => throw new ArgumentOutOfRangeException(nameof(model))
    };

    private void ApplyVoiceParameters(
        MaSound* sound,
        AudioVoiceParameters parameters
    ) {
        m_api.Raw.SoundSetVolume(sound, parameters.volume);
        m_api.Raw.SoundSetPitch(sound, parameters.pitch);
        m_api.Raw.SoundSetPan(sound, parameters.pan);
        if (parameters.spatial is not AudioSpatialOptions spatial)
        {
            m_api.Raw.SoundSetSpatializationEnabled(sound, 0);
            return;
        }

        m_api.Raw.SoundSetSpatializationEnabled(sound, 1);
        m_api.Raw.SoundSetPositioning(sound, MaPositioning.ma_positioning_absolute);
        m_api.Raw.SoundSetPosition(sound, spatial.position.x, spatial.position.y, spatial.position.z);
        m_api.Raw.SoundSetDirection(sound, spatial.direction.x, spatial.direction.y, spatial.direction.z);
        m_api.Raw.SoundSetVelocity(sound, spatial.velocity.x, spatial.velocity.y, spatial.velocity.z);
        m_api.Raw.SoundSetAttenuationModel(sound, ToNativeDistanceModel(spatial.distanceModel));
        m_api.Raw.SoundSetMinDistance(sound, spatial.minDistance);
        m_api.Raw.SoundSetMaxDistance(sound, spatial.maxDistance);
        m_api.Raw.SoundSetRolloff(sound, spatial.rolloff);
        m_api.Raw.SoundSetCone(
            sound,
            spatial.coneInnerAngle * (MathF.PI / 180f),
            spatial.coneOuterAngle * (MathF.PI / 180f),
            spatial.coneOuterGain
        );
        m_api.Raw.SoundSetDopplerFactor(sound, spatial.dopplerFactor);
    }

    private sealed class BusRecord
    {
        internal readonly MaSound* group;
        internal readonly AudioBusID id;
        internal readonly BusRecord? parent;
        internal readonly int depth;
        internal readonly List<NativeProcessor> processors = [];
        internal readonly void* target;
        internal bool muted;
        internal bool paused;
        internal void* tail;
        internal float volume = 1f;

        internal BusRecord(
            AudioBusID id,
            BusRecord? parent,
            MaSound* group,
            void* target
        ) {
            this.id = id;
            this.parent = parent;
            this.depth = parent is null ? 0 : parent.depth + 1;
            this.group = group;
            this.target = target;
            this.tail = group;
        }
    }

    private sealed class VoiceRecord
    {
        internal readonly ulong clipIdentity;
        internal readonly bool loop;
        internal readonly double? scheduledDspTime;
        internal readonly BusRecord bus;
        internal bool startPending;
        internal MaSound* sound;
        internal MiniAudioDecoderBuffer? stream;
        internal AudioVoiceParameters parameters;
        internal AudioPlaybackState state;

        internal VoiceRecord(
            ulong clipIdentity,
            BusRecord bus,
            MaSound* sound,
            AudioPlaybackState state,
            double? scheduledDspTime,
            MiniAudioDecoderBuffer? stream,
            AudioPlayOptions options
        ) {
            this.stream = stream;
            this.loop = options.loop;
            this.parameters = new AudioVoiceParameters(options.volume, options.pitch, options.pan, options.spatial);
            this.clipIdentity = clipIdentity;
            this.bus = bus;
            this.sound = sound;
            this.state = state;
            this.scheduledDspTime = scheduledDspTime;
        }
    }

    private sealed class NativeProcessor
    {
        internal readonly MiniAudioBufferedProcessor? buffered;
        internal readonly bool isDelay;
        internal readonly void* node;

        internal NativeProcessor(
            void* node,
            bool isDelay,
            MiniAudioBufferedProcessor? buffered = null
        ) {
            this.buffered = buffered;
            this.node = node;
            this.isDelay = isDelay;
        }
    }

    private readonly record struct BiquadCoefficients
    {
        internal readonly float b0;
        internal readonly float b1;
        internal readonly float b2;
        internal readonly float a0;
        internal readonly float a1;
        internal readonly float a2;

        internal BiquadCoefficients(
            double b0,
            double b1,
            double b2,
            double a0,
            double a1,
            double a2
        ) {
            this.b0 = checked((float)b0);
            this.b1 = checked((float)b1);
            this.b2 = checked((float)b2);
            this.a0 = checked((float)a0);
            this.a1 = checked((float)a1);
            this.a2 = checked((float)a2);
        }
    }
}

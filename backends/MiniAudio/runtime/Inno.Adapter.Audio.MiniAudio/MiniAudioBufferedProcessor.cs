using System;
using System.Runtime.InteropServices;
using Inno.Audio;
using Inno.Core.Execution;
using Inno.Native.MiniAudio;

namespace Inno.Adapter.Audio.MiniAudio;

internal sealed unsafe class MiniAudioBufferedProcessor : IDisposable
{
    internal const int CAPACITY = 4096;
    private const int BLOCK = 256;

    private readonly MiniAudioContext m_api;
    private readonly int m_channels;
    private readonly int m_sampleRate;
    private readonly float[] m_block;
    private readonly AudioProcessorConfiguration m_configuration;
    private AudioBlockProcessor? m_processor;
    private MaNodeGraph* m_input;
    private MaPcmRb* m_output;
    private MaDataSourceNode* m_node;
    private bool m_graphReady;
    private bool m_ringReady;
    private bool m_nodeReady;
    private bool m_processing;
    private ulong m_submitted;

    internal MiniAudioBufferedProcessor(
        MiniAudioContext api,
        MaNodeGraph* engineGraph,
        int channels,
        int sampleRate,
        AudioProcessorConfiguration configuration
    ) {
        m_api = api;
        m_channels = channels;
        m_sampleRate = sampleRate;
        m_configuration = configuration;
        m_block = new float[BLOCK * channels];
        try
        {
            m_input = (MaNodeGraph*)NativeMemory.AllocZeroed((nuint)sizeof(MaNodeGraph));
            MaNodeGraphConfig graph = m_api.NodeGraphConfigInit((uint)channels);
            Check(m_api.Raw.NodeGraphInit(&graph, null, m_input));
            m_graphReady = true;
            m_output = (MaPcmRb*)NativeMemory.AllocZeroed((nuint)sizeof(MaPcmRb));
            Check(m_api.Raw.PcmRbInit(MaFormat.ma_format_f32, (uint)channels, CAPACITY, null, null, m_output));
            m_ringReady = true;
            m_api.Raw.PcmRbSetSampleRate(m_output, (uint)sampleRate);
            m_node = (MaDataSourceNode*)NativeMemory.AllocZeroed((nuint)sizeof(MaDataSourceNode));
            MaDataSourceNodeConfig output;
            m_api.Raw.DataSourceNodeConfigInit(m_output, &output);
            Check(m_api.Raw.DataSourceNodeInit(engineGraph, &output, null, m_node));
            m_nodeReady = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_processing) throw new InvalidOperationException("An executing audio processor cannot release its block.");
        try
        {
            m_processor?.Dispose();
        }
        catch (Exception exception) when (new RetirementFailure(exception).FindPending() is null)
        {
            ReleaseNodes();
            throw;
        }
        ReleaseNodes();
    }

    internal void* output => m_node;
    internal string? lastFailure { get; private set; }

    internal long underrunFrames
    {
        get
        {
            if (!m_nodeReady) return 0;
            ulong requested = m_api.Raw.NodeGetTime(m_node);
            ulong consumed = m_submitted - m_api.Raw.PcmRbAvailableRead(m_output);
            return requested > consumed ? checked((long)(requested - consumed)) : 0;
        }
    }

    internal bool Attach(
        void* upstream,
        void* target,
        ulong frame,
        AudioBlockProcessor processor
    ) {
        Check(m_api.Raw.NodeGraphSetTime(m_input, frame));
        if (m_api.Raw.NodeAttachOutputBus(m_node, 0, target, 0) != MaResult.MA_SUCCESS) return false;
        if (m_api.Raw.NodeAttachOutputBus(upstream, 0, m_api.Raw.NodeGraphGetEndpoint(m_input), 0) != MaResult.MA_SUCCESS)
        {
            m_api.Raw.NodeDetachOutputBus(m_node, 0);
            return false;
        }
        m_processor = processor;
        return true;
    }

    internal void Pump(uint maximumFrames)
    {
        lastFailure = null;
        if (m_processing)
        {
            throw new InvalidOperationException("An audio effect cannot recursively process its own bus.");
        }
        uint remaining = Math.Min(maximumFrames, m_api.Raw.PcmRbAvailableWrite(m_output));
        m_processing = true;
        try
        {
            while (remaining != 0)
            {
                uint count = Math.Min(remaining, BLOCK);
                void* destination = null;
                Check(m_api.Raw.PcmRbAcquireWrite(m_output, &count, &destination));
                if (count == 0) return;
                Span<float> samples = m_block.AsSpan(0, checked((int)count * m_channels));
                ulong read = 0;
                fixed (float* buffer = samples)
                {
                    Check(m_api.Raw.NodeGraphReadPcmFrames(m_input, buffer, count, &read));
                }
                samples[checked((int)read * m_channels)..].Clear();
                try
                {
                    m_processor!.Process(samples, m_channels, m_sampleRate, m_configuration);
                }
                catch (Exception failure) when (new RetirementFailure(failure).FindPending() is null)
                {
                    samples.Clear();
                    lastFailure = $"Processor '{m_configuration.id}' silenced its block: {failure.Message}";
                }
                samples.CopyTo(new Span<float>(destination, samples.Length));
                Check(m_api.Raw.PcmRbCommitWrite(m_output, count));
                m_submitted += count;
                remaining -= count;
            }
        }
        finally
        {
            m_processing = false;
        }
    }

    private void ReleaseNodes()
    {
        m_processor = null;
        if (m_nodeReady) m_api.Raw.DataSourceNodeUninit(m_node, null);
        if (m_graphReady) m_api.Raw.NodeGraphUninit(m_input, null);
        if (m_ringReady) m_api.Raw.PcmRbUninit(m_output);
        m_nodeReady = m_graphReady = m_ringReady = false;
        NativeMemory.Free(m_node);
        NativeMemory.Free(m_input);
        NativeMemory.Free(m_output);
        m_node = null;
        m_input = null;
        m_output = null;
    }

    private void Check(MaResult result)
    {
        if (result != MaResult.MA_SUCCESS)
        {
            throw new InvalidOperationException($"Audio block processing failed: {result}.");
        }
    }
}

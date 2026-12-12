using System;
using System.IO;
using Inno.Core.Mathematics;

namespace Inno.Runtime;

public sealed partial class RuntimeSession
{
    private const int SIMULATION_STATE_BYTES = sizeof(int) + 2 * sizeof(ulong)
                                               + 8 * sizeof(float) + sizeof(byte) + 2 * sizeof(long);

    /// <summary>
    /// Captures the simulation clock, fixed-step remainder and random stream position on the owner thread.
    /// </summary>
    /// <returns>
    /// A detached fixed-size state image.
    /// </returns>
    /// <remarks>
    /// Capture only at a frame boundary. The bytes belong to this engine build's handoff contract.
    /// </remarks>
    public byte[] CaptureSimulationState()
    {
        using IDisposable scope = EnterExecutionScope();
        using var output = new MemoryStream(SIMULATION_STATE_BYTES);
        using var writer = new BinaryWriter(output);
        (ulong low, ulong high) = m_random.CaptureState();
        writer.Write(m_random.seed);
        writer.Write(low);
        writer.Write(high);
        writer.Write(m_fixedAccumulator);
        m_clock.WriteState(writer);
        return output.ToArray();
    }

    /// <summary>
    /// Initializes the simulation state from a compatible session on the owner thread before the first local tick.
    /// </summary>
    /// <param name="state">
    /// The fixed-size image from <see cref="CaptureSimulationState"/>.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// This session has already advanced a local frame.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The supplied image has an invalid size or state.
    /// </exception>
    public void RestoreSimulationState(ReadOnlySpan<byte> state)
    {
        using IDisposable scope = EnterExecutionScope();
        if (m_hasTicked)
        {
            throw new InvalidOperationException("The runtime session has already advanced.");
        }
        if (state.Length != SIMULATION_STATE_BYTES)
        {
            throw new InvalidDataException("The simulation state has an invalid length.");
        }
        using var input = new MemoryStream(state.ToArray(), writable: false);
        using var reader = new BinaryReader(input);
        int seed = reader.ReadInt32();
        ulong low = reader.ReadUInt64();
        ulong high = reader.ReadUInt64();
        float remainder = reader.ReadSingle();
        if ((low | high) == 0 || !float.IsFinite(remainder) || remainder < 0 || remainder >= options.fixedDeltaTime)
        {
            throw new InvalidDataException("The simulation state has an invalid random stream or fixed-step remainder.");
        }
        var random = new RandomStream((low, high));
        m_clock.RestoreState(reader);
        m_fixedAccumulator = remainder;
        m_random.RestoreState(seed, random);
    }
}

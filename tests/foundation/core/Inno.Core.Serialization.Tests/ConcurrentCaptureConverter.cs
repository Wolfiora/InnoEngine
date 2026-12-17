using System;
using Inno.Core.Serialization.Converters;

namespace Inno.Core.Serialization.Tests;

internal sealed class ConcurrentCaptureConverter : SerializationConverter<ConcurrentCaptureValue>, IDisposable
{
    private readonly ConcurrentCaptureProbe? m_probe;

    /// <summary>
    /// Records construction of the converter owned by the captured generation.
    /// </summary>
    public ConcurrentCaptureConverter()
    {
        m_probe = ConcurrentCaptureProbe.current;
        m_probe?.RecordConstruction();
    }

    /// <inheritdoc/>
    public override void Write(
        SerializationWriter writer,
        ConcurrentCaptureValue value
    ) => writer.Write("count", value.count);

    /// <inheritdoc/>
    public override ConcurrentCaptureValue Read(SerializationReader reader) => new(reader.Read<int>("count"));

    /// <inheritdoc/>
    public void Dispose() => m_probe?.RecordDisposal();
}

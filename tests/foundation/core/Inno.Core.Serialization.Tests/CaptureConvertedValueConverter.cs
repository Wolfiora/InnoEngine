using Inno.Core.Serialization.Converters;

namespace Inno.Core.Serialization.Tests;

internal sealed class CaptureConvertedValueConverter : SerializationConverter<CaptureConvertedValue>
{
    private int m_calls;

    public override void Write(
        SerializationWriter writer,
        CaptureConvertedValue value
    ) {
        value.onWrite?.Invoke();
        writer.Write("number", value.number);
        writer.Write("call", ++m_calls);
    }

    public override CaptureConvertedValue Read(SerializationReader reader) => new(reader.Read<int>("number"));
}

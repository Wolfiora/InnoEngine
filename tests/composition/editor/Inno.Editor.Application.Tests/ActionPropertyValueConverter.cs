using System.Collections.Generic;
using Inno.Core.Serialization;
using Inno.Core.Serialization.Converters;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed class ActionPropertyValueConverter : SerializationConverter<ActionPropertyValue>
{
    public override void Write(
        SerializationWriter writer,
        ActionPropertyValue value
    ) {
        writer.Write("labels", value.labels);
        writer.Write("linked", value.linked);
    }

    public override ActionPropertyValue Read(SerializationReader reader)
        => new()
    {
        labels = reader.Read<List<string>>("labels"),
        linked = reader.Read<GameObject?>("linked")
    };
}

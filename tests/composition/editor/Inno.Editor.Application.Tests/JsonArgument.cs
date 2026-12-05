using System.Collections.Generic;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Editor.Application.Tests;

[GenerateSerializationConverter]
public sealed class JsonArgument : ISerializable
{
    [SerializableProperty]
    public Dictionary<string, int> values { get; set; } = [];

    [SerializableProperty]
    public byte[] data { get; set; } = [];

    [SerializableProperty]
    public double number { get; set; }

    [SerializableProperty]
    public PropertyVisibility visibility { get; set; }

    [SerializableProperty]
    public int? optional { get; set; }

    [SerializableProperty]
    public TypeRef type { get; set; }

    [SerializableProperty]
    public JsonArgument? child { get; set; }
}

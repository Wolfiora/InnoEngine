using System.Collections.Generic;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

[StableTypeID("ad19ddbe-84c3-4bfe-b2c1-b019d65b4a5b")]
public sealed class ActionPropertyValue : ISerializable
{
    [SerializableProperty]
    public List<string> labels { get; set; } = [];

    [SerializableProperty]
    public GameObject? linked { get; set; }
}

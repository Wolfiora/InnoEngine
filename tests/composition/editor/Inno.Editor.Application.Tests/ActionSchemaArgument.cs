using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Editor.Application.Tests;

public sealed class ActionSchemaArgument : ISerializable
{
    public static int constructionCount;

    public ActionSchemaArgument()
    {
        constructionCount++;
    }

    [SerializableProperty]
    public ActionSchemaArgument? child { get; set; }

    [SerializableProperty]
    public TypeRef component { get; set; }

    [SerializableProperty]
    public int? amount { get; set; }

    [SerializableProperty]
    public string[] names { get; set; } = [];

    [SerializableProperty(PropertyVisibility.SerializeOnly)]
    public string outputOnly { get; set; } = string.Empty;

    [SerializableProperty(PropertyVisibility.Transient)]
    public string transient { get; set; } = string.Empty;
}

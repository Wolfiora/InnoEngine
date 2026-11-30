using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Editor.Annotations;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

[StableTypeID("fc0e0558-746d-4527-b322-afb5eb7fec77")]
public sealed class PropertyQueryComponent : GameComponent
{
    [SerializableProperty]
    public TextAsset? text { get; set; }

    [SerializableProperty]
    public JsonArgument? recursive { get; set; }

    [SerializableProperty]
    public decimal price { get; set; }

    [SerializableProperty]
    public bool advanced { get; set; }

    [SerializableProperty]
    [ShowIf(nameof(advanced))]
    public int detail { get; set; }

    [SerializableProperty(PropertyVisibility.Hide)]
    public int hidden { get; set; }
}

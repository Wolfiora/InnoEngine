using Inno.Core.Serialization;
using Inno.Editor.Annotations;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Hosting.Tests;

[StableTypeID("c6b77335-ec60-4317-9a6a-d6556746a7a3")]
public sealed class ActionWorkflowComponent : GameComponent
{
    [SerializableProperty]
    [Range(0, 100)]
    public int amount { get; set; }

    [SerializableProperty]
    public GameObject? linked { get; set; }

    [SerializableProperty]
    [InspectorReadOnly]
    public int locked { get; set; }

    protected override void Reset() => amount = 0;
}

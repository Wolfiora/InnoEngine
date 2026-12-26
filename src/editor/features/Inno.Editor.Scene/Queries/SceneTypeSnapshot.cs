using System;

namespace Inno.Editor.Scene;

/// <summary>
/// Describes a current concrete scene extension without retaining its CLR declaration.
/// </summary>
public sealed class SceneTypeSnapshot
{
    [System.Text.Json.Serialization.JsonConstructor]
    internal SceneTypeSnapshot(
        Guid typeID,
        string name,
        SceneObjectKind kind
    ) {
        this.typeID = typeID;
        this.name = name;
        this.kind = kind;
    }

    /// <summary>
    /// Gets the stable type identity accepted by the component or system action's TypeRef argument.
    /// </summary>
    public Guid typeID { get; }

    /// <summary>
    /// Gets the captured qualified name for display and discovery, not activation by name.
    /// </summary>
    public string name { get; }

    /// <summary>
    /// Gets whether this declaration is a component or a system.
    /// </summary>
    public SceneObjectKind kind { get; }
}

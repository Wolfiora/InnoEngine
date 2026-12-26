using System.Text.Json.Serialization;

namespace Inno.Scripting.Execution;

[JsonSerializable(typeof(ScriptExecutionSceneEdit))]
[JsonSerializable(typeof(ScriptExecutionSceneEditReceipt))]
[JsonSerializable(typeof(ScriptExecutionHierarchy))]
[JsonSerializable(typeof(ScriptExecutionHierarchyDelta))]
[JsonSerializable(typeof(ScriptExecutionInspection))]
internal sealed partial class SceneEditJsonContext : JsonSerializerContext
{
    internal void BindEditContracts()
    {
        // Bind both directions with the initial scene protocol, before the first interactive preview or commit.
        _ = ScriptExecutionSceneEdit;
        _ = ScriptExecutionSceneEditReceipt;
    }
}

using System.Text.Json.Serialization;

namespace Inno.Scripting.Execution;

[JsonSerializable(typeof(ScriptExecutionSceneEdit))]
[JsonSerializable(typeof(ScriptExecutionSceneEditReceipt))]
[JsonSerializable(typeof(ScriptExecutionHierarchy))]
[JsonSerializable(typeof(ScriptExecutionHierarchyDelta))]
[JsonSerializable(typeof(ScriptExecutionInspection))]
internal sealed partial class SceneEditJsonContext : JsonSerializerContext;

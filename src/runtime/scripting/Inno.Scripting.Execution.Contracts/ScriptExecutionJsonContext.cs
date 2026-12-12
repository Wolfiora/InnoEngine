using System.Text.Json.Serialization;

namespace Inno.Scripting.Execution;

[JsonSerializable(typeof(ScriptExecutionGeneration))]
internal sealed partial class ScriptExecutionJsonContext : JsonSerializerContext;

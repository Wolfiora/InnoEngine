using System.Text.Json.Serialization;

namespace Inno.Editor.Scene;

[JsonSerializable(typeof(PlaySceneHistoryData))]
internal sealed partial class PlaySceneHistoryJsonContext : JsonSerializerContext;

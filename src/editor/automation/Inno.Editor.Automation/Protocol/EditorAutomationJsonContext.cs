using System.Collections.Generic;
using System.Text.Json.Serialization;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

namespace Inno.Editor.Automation;

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(EditorAutomationRequest))]
[JsonSerializable(typeof(EditorAutomationResponse))]
[JsonSerializable(typeof(EditorAutomationSession))]
[JsonSerializable(typeof(EditorActionResult))]
[JsonSerializable(typeof(EditorActionAvailability))]
[JsonSerializable(typeof(EditorSelectionSnapshot))]
[JsonSerializable(typeof(EditorHistorySnapshot))]
[JsonSerializable(typeof(IReadOnlyList<EditorActionDescriptor>))]
[JsonSerializable(typeof(IReadOnlyList<EditorDocumentSnapshot>))]
[JsonSerializable(typeof(IReadOnlyList<EditorPanelSnapshot>))]
[JsonSerializable(typeof(IReadOnlyList<EditorDiagnosticSnapshot>))]
[JsonSerializable(typeof(IReadOnlyList<SceneObjectSnapshot>))]
[JsonSerializable(typeof(IReadOnlyList<SceneTypeSnapshot>))]
[JsonSerializable(typeof(IReadOnlyList<SceneAssetSnapshot>))]
[JsonSerializable(typeof(IReadOnlyList<ScenePropertySnapshot>))]
[JsonSerializable(typeof(IReadOnlyList<EditorPreviewSnapshot>))]
[JsonSerializable(typeof(Dictionary<string, EditorActionResult>))]
internal sealed partial class EditorAutomationJsonContext : JsonSerializerContext;

using System.Collections.Generic;
using System.Text.Json.Serialization;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(EditorAutomationRequest))]
[JsonSerializable(typeof(EditorAutomationResponse))]
[JsonSerializable(typeof(EditorAutomationSession))]
[JsonSerializable(typeof(EditorActionResult))]
[JsonSerializable(typeof(EditorActionAvailability))]
[JsonSerializable(typeof(EditorSelectionSnapshot))]
[JsonSerializable(typeof(EditorHistorySnapshot))]
[JsonSerializable(typeof(EditorEventPage))]
[JsonSerializable(typeof(IReadOnlyList<EditorActionDescriptor>))]
[JsonSerializable(typeof(IReadOnlyList<EditorQueryDescriptor>))]
[JsonSerializable(typeof(IReadOnlyList<EditorDocumentSnapshot>))]
[JsonSerializable(typeof(IReadOnlyList<EditorPanelSnapshot>))]
[JsonSerializable(typeof(IReadOnlyList<EditorDiagnosticSnapshot>))]
[JsonSerializable(typeof(Dictionary<string, EditorActionResult>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class EditorAutomationJsonContext : JsonSerializerContext;

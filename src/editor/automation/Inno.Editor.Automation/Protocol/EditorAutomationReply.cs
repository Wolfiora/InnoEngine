using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

internal readonly record struct EditorAutomationReply(
    EditorAutomationResponse receipt,
    EditorActionArtifact? payload = null
);

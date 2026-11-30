using System;
using Inno.Core.Diagnostics;
using Inno.Editor.ImGui;
using Inno.Editor.Interactions;

namespace Inno.Editor.Panel.Inspector;

internal static class InspectorMissingDiagnostics
{
    internal static void Draw(
        IEditorQueries queries,
        Guid typeID
    ) {
        foreach (EditorDiagnosticSnapshot snapshot in queries.GetDiagnosticsForType(typeID))
        {
            Diagnostic diagnostic = snapshot.diagnostic;
            DiagnosticOrigin origin = diagnostic.origin!;
            EditorUISession.current.widgets.WrappedText(
                $"Plugin activation rejected: {origin.providerID ?? origin.ownerID}, candidate {origin.generation}. "
                + $"Diagnostic {diagnostic.id:D}."
            );
            if (diagnostic.location is { } location)
            {
                EditorUISession.current.widgets.WrappedText(location.sourcePath);
            }
            EditorUISession.current.widgets.WrappedText(diagnostic.message);
        }
    }
}

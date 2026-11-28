using System;
using Inno.Core.Graphs;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorWorkspace
{
    internal EditorActionRequest CreateEditRequest(
        Draft draft,
        ShaderGraphSnapshot snapshot,
        GraphDocument candidate,
        string name
    ) => interactions.CreateRequest(
        ShaderActionIDs.C_EDIT_DRAFT,
        new ShaderGraphEdit
        {
            assignment = documents.CaptureAssignment(draft.source, candidate, snapshot.token),
            name = name
        }
    );

    internal void Apply(
        Draft draft,
        ShaderGraphSnapshot snapshot,
        GraphDocument candidate,
        string name
    ) {
        EditorActionResult result = interactions.Execute(CreateEditRequest(draft, snapshot, candidate, name));
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
    }
}

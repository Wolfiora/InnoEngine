using System.IO;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("project/current", description = "Reads the current project name and directory.")]
internal sealed class CurrentProjectQuery(EditorContext editor) : EditorQuery<ProjectSnapshot>
{
    /// <inheritdoc/>
    protected override ProjectSnapshot Capture(EditorQueryContext context)
    {
        string path = Path.TrimEndingDirectorySeparator(editor.projectDirectory);
        return new ProjectSnapshot(Path.GetFileName(path), path);
    }
}

internal sealed record ProjectSnapshot(
    string name,
    string directory
);

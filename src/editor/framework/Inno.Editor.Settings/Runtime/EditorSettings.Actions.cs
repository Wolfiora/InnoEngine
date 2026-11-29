using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Settings;

public sealed partial class EditorSettings
{
    /// <summary>
    /// Gets the workspace-owned revision of committed values; Apply, Undo and Redo invalidate earlier proposals.
    /// </summary>
    public Guid revision { get; private set; } = Guid.NewGuid();

    internal EditorActionState QueryEdit(EditorSettingsEdit edit)
    {
        if (edit.values is null || edit.resets is null || edit.values.Values.Any(static value => value is null))
        {
            return new EditorActionState(true, false, unavailableReason: "Settings require detached values and reset paths.");
        }
        try
        {
            foreach (string path in edit.values.Keys.Concat(edit.resets))
            {
                _ = ResolveField(path);
            }
            return EditorActionState.enabled;
        }
        catch (ArgumentException failure)
        {
            return new EditorActionState(true, false, unavailableReason: failure.Message);
        }
    }

    internal EditorActionResult ApplyEdit(EditorSettingsEdit edit)
    {
        if (edit.revision != revision || edit.catalogRevision != catalogRevision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Editor settings changed after these values were staged.");
        }
        bool changed = ApplyValues(edit.values, new HashSet<string>(edit.resets, StringComparer.Ordinal));
        return EditorActionResult.SuccessWithValues(new Dictionary<string, string> { ["changed"] = changed ? "true" : "false" });
    }
}

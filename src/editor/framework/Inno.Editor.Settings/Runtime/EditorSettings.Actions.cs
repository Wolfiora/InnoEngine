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

    internal EditorActionAvailability QueryEdit(EditorSettingsEdit edit)
    {
        if (edit.values is null || edit.resets is null || edit.values.Values.Any(static value => value is null))
        {
            return new EditorActionAvailability("Settings require detached values and reset paths.");
        }
        try
        {
            foreach (string path in edit.values.Keys.Concat(edit.resets))
            {
                _ = ResolveField(path);
            }
            return new EditorActionAvailability();
        }
        catch (ArgumentException failure)
        {
            return new EditorActionAvailability(failure.Message);
        }
    }

    internal EditorActionResult ApplyEdit(EditorSettingsEdit edit)
    {
        if (edit.revision != revision || edit.catalogRevision != catalogRevision)
        {
            return new EditorActionResult(EditorActionStatus.Conflict, "Editor settings changed after these values were staged.");
        }
        bool changed = ApplyValues(edit.values, new HashSet<string>(edit.resets, StringComparer.Ordinal));
        return new EditorActionResult(new Dictionary<string, string> { ["changed"] = changed ? "true" : "false" });
    }
}

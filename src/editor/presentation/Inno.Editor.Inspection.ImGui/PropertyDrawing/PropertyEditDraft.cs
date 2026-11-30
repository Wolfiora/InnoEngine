using System;
using Inno.Editor.Inspection;

namespace Inno.Editor.Inspection.ImGui;

/// <summary>
/// Collects nested changes to one detached root value before submitting one feature proposal.
/// </summary>
internal sealed class PropertyEditDraft(
    object owner,
    string propertyName,
    string path,
    Func<object?> read,
    IInspectionPropertyEditService edits
) {
    private bool m_changing;

    internal string path { get; } = path;

    internal void Change(
        Action mutation,
        string historyName,
        string? mergeKey,
        string? componentName
    ) {
        bool nested = m_changing;
        m_changing = true;
        try
        {
            mutation();
        }
        finally
        {
            m_changing = nested;
        }
        if (!nested)
        {
            _ = edits.ChangeProperty(owner, propertyName, read(), historyName, mergeKey, componentName);
        }
    }
}

using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal static class AvaloniaPanelQuery
{
    internal static List<T> Capture<T>(
        IEditorInteractionHost interactions,
        Action<string?> reportStatus,
        string query,
        EditorObjectReference[]? targets = null,
        string? argumentJson = null
    ) {
        const int PAGE_SIZE = 250;
        List<T> snapshots = [];
        while (true)
        {
            EditorQueryResult result = interactions.CaptureQuery(
                new EditorQueryRequest(query, targets, argumentJson, offset: snapshots.Count, count: PAGE_SIZE)
            );
            if (result.value is not IReadOnlyList<T> page)
            {
                reportStatus(result.message);
                return snapshots;
            }
            snapshots.AddRange(page);
            if (page.Count < PAGE_SIZE)
            {
                return snapshots;
            }
        }
    }
}

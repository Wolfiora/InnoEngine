using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Inno.Testing.EditorJourney;

/// <summary>
/// Cycles every available product panel against a saved document in the running native Editor.
/// </summary>
internal sealed class PanelLifecycle(EditorSession session)
{
    internal async Task RunAsync(string directory)
    {
        var document = new SceneDocument(session);
        await document.CreateAsync("Panel Lifecycle Acceptance", "Lifecycle");
        await session.ExecuteAsync("editor/save");
        await document.VerifySavedAsync();
        Panel[] panels = await session.QueryAsync<Panel[]>("editor/panels");
        Panel[] original = panels.OrderBy(panel => panel.id, StringComparer.Ordinal).ToArray();
        if (original.Length < 8 || original.Any(panel => !panel.isAvailable))
        {
            throw new InvalidDataException("The complete Editor must expose its eight standard panels and keep every panel available.");
        }
        await SetPanelsAsync(original, true);
        await SetPanelsAsync(original, false);
        History history = await session.QueryAsync<History>("editor/history");
        if (history.isFaulted || history.residentBytes is null || history.diskBytes is null)
        {
            throw new InvalidDataException("Expected healthy Editor history with storage counters.");
        }
        Selection selection = await session.QueryAsync<Selection>("editor/selection");
        SceneItem[] scenes = await session.QueryAsync<SceneItem[]>("scene/scenes");
        await SetPanelsAsync(original, true);
        await SetPanelsAsync(original, false);
        if (await session.QueryAsync<History>("editor/history") != history
            || !(await session.QueryAsync<Selection>("editor/selection")).references.SequenceEqual(selection.references)
            || !(await session.QueryAsync<SceneItem[]>("scene/scenes")).SequenceEqual(scenes)
        ) {
            throw new InvalidDataException("Panel open/close changed history, selection or the scene documents.");
        }
        await SetPanelsAsync(original, null);
        File.WriteAllLines(
            Path.Combine(directory, "panel-lifecycle.tsv"),
            new[] { "panel\tcompleted-open-close-cycles", "protocol\tAttached Editor CLI and native product drawing" }
                .Concat(original.Select(panel => panel.id + "\t1"))
        );
    }

    private async Task SetPanelsAsync(
        Panel[] original,
        bool? open
    ) {
        foreach (Panel panel in original)
        {
            await session.ExecuteAsync((open ?? panel.isOpen) ? "editor/open-panel" : "editor/close-panel", panel.id);
        }
        Panel[] panels;
        do
        {
            panels = await session.QueryAsync<Panel[]>("editor/panels");
            foreach (Panel panel in original)
            {
                Panel current = panels.Single(candidate => candidate.id == panel.id);
                if (!current.isAvailable || current.isOpen != (open ?? panel.isOpen))
                {
                    throw new InvalidDataException($"Panel state or native drawing failed for {panel.id}.");
                }
            }
        }
        while (panels.Any(panel => panel.isClosing));
    }

    private sealed record History(
        string? undoName,
        string? redoName,
        int undoCount,
        int redoCount,
        long? residentBytes,
        long? diskBytes,
        bool isFaulted
    );
}

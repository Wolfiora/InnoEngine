using System;
using System.IO;
using System.Linq;
using InnoEditor.Interactions;
using InnoEditor.Scene;
using InnoEngine.Scene;

namespace EditorUIAcceptance;

/// <summary>
/// Exercises the normal product panel protocol from an ordinary source Editor extension.
/// </summary>
[EditorModule("tests.editor-ui.panel-lifecycle", order: 10_000)]
public sealed class PanelLifecycle : EditorModule
{
    private IEditorSceneWorkspace m_workspace = null!;
    private SceneEdits m_edits = null!;
    private string[] m_panels = [];
    private bool[] m_originalOpenStates = [];
    private string? m_undoName;
    private string? m_redoName;
    private long m_historyResidentBytes;
    private long m_historyDiskBytes;
    private int m_selectionCount;
    private int m_sceneCount;
    private bool m_panelsOpened;
    private int m_frame;
    private bool m_reopened;
    private bool m_baselineCaptured;
    private bool m_completed;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_workspace = context.modules.Get<IEditorSceneWorkspace>();
        m_edits = context.modules.Get<SceneEdits>();
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        if (m_completed)
        {
            return;
        }
        if (m_panels.Length == 0)
        {
            if (m_workspace.scenes.Count == 0)
            {
                // The panels draw a saved, clean scene with real objects, as they would for an opened scene asset.
                GameScene scene = m_edits.CreateScene();
                m_edits.RenameScene(scene, "Panel Lifecycle Acceptance");
                m_edits.RenameGameObject(m_edits.CreateGameObject(scene), "Lifecycle First");
                m_edits.RenameGameObject(m_edits.CreateGameObject(scene), "Lifecycle Second");
                _ = m_workspace.Save(scene, string.Empty);
            }
            m_panels = context.queries.GetPanels().Select(static panel => panel.id).Order(StringComparer.Ordinal).ToArray();
            if (m_panels.Length < 8)
            {
                throw new InvalidOperationException("The complete Editor product must expose its eight standard panels.");
            }
            m_originalOpenStates = new bool[m_panels.Length];
            for (int index = 0; index < m_panels.Length; index++)
            {
                string panel = m_panels[index];
                EditorPanelSnapshot state = context.queries.GetPanels().Single(value => value.id == panel);
                m_originalOpenStates[index] = state.isOpen;
                if (!state.isAvailable || !SetPanelOpen(context, panel, true))
                {
                    throw new InvalidOperationException("The product could not open panel '" + panel + "' for preparation.");
                }
            }
            m_panelsOpened = true;
            return;
        }
        if (m_panelsOpened)
        {
            m_panelsOpened = false;
            foreach (string panel in m_panels)
            {
                if (!SetPanelOpen(context, panel, false))
                {
                    throw new InvalidOperationException("The product could not close panel '" + panel + "' after preparation.");
                }
            }
            return;
        }
        bool expectedOpen = (m_frame++ & 1) != 0;
        foreach (string panelID in m_panels)
        {
            EditorPanelSnapshot panel = context.queries.GetPanels().Single(value => value.id == panelID);
            if (!panel.isAvailable || panel.isOpen != expectedOpen)
            {
                throw new InvalidOperationException("Panel state or native drawing failed for '" + panel.id + "'.");
            }
        }
        if (expectedOpen)
        {
            m_reopened = true;
        }
        else
        {
            VerifyDocumentState(context);
        }
        if (m_reopened && !expectedOpen)
        {
            for (int index = 0; index < m_panels.Length; index++)
            {
                bool restored = m_originalOpenStates[index]
                                ? SetPanelOpen(context, m_panels[index], true)
                                : SetPanelOpen(context, m_panels[index], false);
                if (!restored)
                {
                    throw new InvalidOperationException("The product could not restore panel '" + m_panels[index] + "'.");
                }
            }
            string directory = Path.Combine(context.projectDirectory, "Library", "Acceptance");
            Directory.CreateDirectory(directory);
            File.WriteAllLines(
                Path.Combine(directory, "panel-lifecycle.tsv"),
                new[] { "panel\tcompleted-open-close-cycles", "protocol\tEditorContext actions and queries / actual product drawing" }
                    .Concat(m_panels.Select(static panel => panel + "\t1"))
            );
            string completion = Path.Combine(directory, "journey-completed.txt");
            File.WriteAllText(completion + ".pending", "Lifecycle");
            File.Move(completion + ".pending", completion);
            m_completed = true;
            return;
        }
        foreach (string panel in m_panels)
        {
            bool changed = SetPanelOpen(context, panel, !expectedOpen);
            if (!changed)
            {
                throw new InvalidOperationException("The panel protocol rejected '" + panel + "'.");
            }
        }
    }

    private void VerifyDocumentState(EditorContext context)
    {
        IEditorHistory history = context.history;
        int selectionCount = context.queries.GetSelection().references.Count;
        if (!m_baselineCaptured)
        {
            m_undoName = history.undoName;
            m_redoName = history.redoName;
            m_historyResidentBytes = history.residentBytes;
            m_historyDiskBytes = history.diskBytes;
            m_selectionCount = selectionCount;
            m_sceneCount = m_workspace.scenes.Count;
            m_baselineCaptured = true;
        }
        if (history.isFaulted || history.undoName != m_undoName || history.redoName != m_redoName
            || history.residentBytes != m_historyResidentBytes || history.diskBytes != m_historyDiskBytes
            || selectionCount != m_selectionCount || m_workspace.scenes.Count != m_sceneCount
        ) {
            throw new InvalidOperationException(
                "Window-only lifecycle operations changed Edit selection, scenes or committed History state."
            );
        }
    }

    private static bool SetPanelOpen(
        EditorContext context,
        string panel,
        bool open
    ) => context.actions.Execute(context.actions.CreateRequest(open ? "editor/open-panel" : "editor/close-panel", panel)).succeeded;
}

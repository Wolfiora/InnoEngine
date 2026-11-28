using System;
using System.Numerics;
using Inno.Core.Logging;
using Inno.Editor.Core;
using Inno.Editor.ImGui;
using Inno.Editor.ImGui.ImGuiWidget;
using Inno.Editor.Inspection;
using Inno.Editor.Inspection.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Scene;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.Inspector;

/// <summary>
/// Draws the registered inspector for the current editor selection.
/// </summary>
[EditorPanel("scene.inspector", "Inspector", order: 200, menuPath: "Workspace")]
internal sealed class InspectorPanel : EditorPanel
{
    private readonly SceneInspectionModule m_inspection;
    private readonly EditorInteractions m_interactions;
    private readonly IEditorPlayMode m_playMode;
    private readonly SceneEdits m_sceneEdits;
    private readonly InspectorTargetHeader m_targetHeader;
    private readonly Logger m_log;
    private string m_failureState = string.Empty;

    /// <summary>
    /// Creates the panel.
    /// </summary>
    /// <param name="inspection">
    /// The scene inspection module that owns drawer registries and property rendering.
    /// </param>
    /// <param name="interactions">
    /// The active editor interaction entry point.
    /// </param>
    /// <param name="sceneEdits">
    /// The scene command service used to inspect edit permissions.
    /// </param>
    /// <param name="playMode">
    /// The current simulation state used to explain temporary scene edits.
    /// </param>
    /// <param name="logs">
    /// The application log router used for inspector presentation failures.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name = "inspection"/> or <paramref name="interactions"/> is <see langword="null"/>.
    /// </exception>
    internal InspectorPanel(
        SceneInspectionModule inspection,
        EditorInteractions interactions,
        SceneEdits sceneEdits,
        IEditorPlayMode playMode,
        LogRouter logs
    ) {
        ArgumentNullException.ThrowIfNull(inspection);
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(sceneEdits);
        ArgumentNullException.ThrowIfNull(playMode);
        m_inspection = inspection;
        m_interactions = interactions;
        m_sceneEdits = sceneEdits;
        m_playMode = playMode;
        ArgumentNullException.ThrowIfNull(logs);
        m_log = logs.CreateLogger<InspectorPanel>();
        m_targetHeader = new InspectorTargetHeader();
    }

    /// <summary>
    /// Gets whether use window padding is enabled for this implementation.
    /// </summary>
    public override bool useWindowPadding => false;

    /// <summary>
    /// Lets the inspector content child own vertical scrolling.
    /// </summary>
    public override bool allowScrolling => false;

    /// <summary>
    /// Draws this feature using the current editor presentation context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnDraw(EditorContext context)
    {
        bool visible = Gui.BeginChild("##InspectorScrollRegion", Vector2.Zero, (ImGuiChildFlags.None), (ImGuiWindowFlags.NoSavedSettings));
        try
        {
            if (visible)
            {
                EditorUI.current.widgets.ConstrainedContent("##InspectorContent", () => DrawContent(context));
            }
        }
        finally
        {
            Gui.EndChild();
        }
    }

    private void DrawContent(EditorContext context)
    {
        object? target = m_targetHeader.Resolve(
            m_interactions,
            m_interactions.selection.count > 1 ? m_interactions.selection.Capture() : m_interactions.selection.selectedTarget
        );
        if (target is null)
        {
            m_failureState = string.Empty;
            EditorUI.current.widgets.Hint("Select an asset or scene object.");
            return;
        }

        if (!m_inspection.TryResolve(context, target, out IInspectionDrawer? drawer, out InspectionDrawContext? drawContext)
            || drawer is null
            || drawContext is null
        ) {
            m_failureState = string.Empty;
            EditorUI.current.widgets.Hint($"No inspector drawer is registered for {target.GetType().Name}.");
            return;
        }

        bool sceneTarget = target is EngineObject;
        bool readOnlyScene = target is EngineObject sceneObject && !m_sceneEdits.CanEdit(sceneObject);
        string? notice = readOnlyScene ? "Read-only scene source. Import it into Project Assets to edit." : sceneTarget
            && m_playMode.isPlaying ? "Play Mode edits are temporary. Stopping Play restores the Edit scene." : null;
        try
        {
            m_targetHeader.Draw(drawer, drawContext, readOnlyScene, notice);
            Gui.BeginDisabled(readOnlyScene);
            try
            {
                EditorUI.current.widgets.SectionLayout(() => drawer.Draw(drawContext));
            }
            finally
            {
                Gui.EndDisabled();
            }

            m_failureState = string.Empty;
        }
        catch (Exception exception)
        {
            EditorUI.current.widgets.ColoredText(EditorPalette.error, $"Inspector failed: {exception.Message}");
            string failureState = $"{target.GetType().FullName}:{exception}";
            if (!string.Equals(m_failureState, failureState, StringComparison.Ordinal))
            {
                m_log.Write(
                    LogLevel.Error,
                    "Inspector failed for target '{0}': {1}",
                    [target.GetType().FullName ?? target.GetType().Name, exception]
                );
                m_failureState = failureState;
            }
        }
    }
}

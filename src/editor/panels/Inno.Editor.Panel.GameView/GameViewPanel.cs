using System;
using System.Collections.Generic;
using System.Numerics;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.ImGui;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.Editor.Settings;
using Inno.References;
using Inno.Rendering;
using Inno.Rendering.Runtime;
using Inno.Runtime;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using EngineColor = Inno.Core.Mathematics.Color;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.GameView;

/// <summary>
/// Presents the active Plugin provider for the open Game viewport purpose.
/// </summary>
[EditorPanel("rendering.game-view", "Game", order: 220, menuPath: "Viewports")]
internal sealed class GameViewPanel : EditorPanel
{
    private const string C_VIEWPORT_ID = EditorViewportInputs.C_GAME_VIEW;
    private static readonly EditorViewportKindID KIND = new("inno.editor.viewport.game");
    private static readonly Vector2 UNAVAILABLE_PADDING = new(48f, 32f);
    private readonly EditorRenderingModule m_rendering;
    private readonly IEditorGameScenePresentation m_scenePresentation;
    private readonly IEditorPlayMode m_playMode;
    private readonly EditorPlayModeLoop m_playModeLoop;
    private readonly EditorViewportInputs m_inputCapture;
    private readonly EditorSettings m_editorSettings;
    private readonly ProjectSettingsStore m_projectSettings;
    private IDisposable? m_settingsSubscription;
    private Vector4 m_backgroundColor;
    private GamePresentationSettings m_presentation = new();
    private long m_presentationRevision = -1;

    internal GameViewPanel(
        EditorRenderingModule rendering,
        IEditorGameScenePresentation scenePresentation,
        IEditorPlayMode playMode,
        EditorPlayModeLoop playModeLoop,
        EditorViewportInputs inputCapture,
        EditorSettings editorSettings,
        ProjectSettingsStore projectSettings
    ) {
        ArgumentNullException.ThrowIfNull(rendering);
        ArgumentNullException.ThrowIfNull(scenePresentation);
        ArgumentNullException.ThrowIfNull(playMode);
        ArgumentNullException.ThrowIfNull(playModeLoop);
        ArgumentNullException.ThrowIfNull(inputCapture);
        ArgumentNullException.ThrowIfNull(editorSettings);
        ArgumentNullException.ThrowIfNull(projectSettings);
        m_rendering = rendering;
        m_scenePresentation = scenePresentation;
        m_playMode = playMode;
        m_playModeLoop = playModeLoop;
        m_inputCapture = inputCapture;
        m_editorSettings = editorSettings;
        m_projectSettings = projectSettings;
    }

    /// <summary>
    /// Gets whether use window padding is enabled for this implementation.
    /// </summary>
    public override bool useWindowPadding => false;

    /// <summary>
    /// Gets whether allow scrolling is enabled for this implementation.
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
        using IDisposable presentationScope = m_playModeLoop.EnterPresentationScope();
        _ = context;
        Vector2 available = Gui.GetContentRegionAvailable();
        if (available.X <= 0f || available.Y <= 0f)
        {
            return;
        }
        RefreshPresentationSettings();
        float framebufferScale = Gui.GetInput().framebufferScale.X;
        if (!float.IsFinite(framebufferScale) || framebufferScale <= 0f)
        {
            framebufferScale = 1f;
        }
        GameViewportLayout layout = CalculateLayout(available, m_presentation, framebufferScale);
        m_rendering.SetPresentation(
            C_VIEWPORT_ID,
            new EditorViewportPresentation(
                new EngineColor(m_backgroundColor.X, m_backgroundColor.Y, m_backgroundColor.Z, m_backgroundColor.W),
                framebufferScale
            )
        );
        m_rendering.SetContentScope(C_VIEWPORT_ID, CreateContentScope());
        m_rendering.SetOutputInput(
            C_VIEWPORT_ID,
            m_playMode.isPlaying
            ? m_inputCapture.GetOutputInput(C_VIEWPORT_ID, m_playModeLoop.inputSnapshot, layout.pixelWidth, layout.pixelHeight)
            : RenderOutputInput.suspended
        );
        if (!m_rendering.TrySubmit(KIND, C_VIEWPORT_ID, layout.pixelWidth, layout.pixelHeight, out EditorViewportOutput output))
        {
            m_inputCapture.ReportOutput(C_VIEWPORT_ID, 0, 0, 0);
            DrawUnavailable(available, m_rendering.GetCompositionError(C_VIEWPORT_ID) ?? "No rendering model contributes to Game View.");
            return;
        }

        m_inputCapture.ReportOutput(C_VIEWPORT_ID, output.generation, output.pixelWidth, output.pixelHeight);

        if (!output.isReady)
        {
            DrawUnavailable(available, "Preparing Game View GPU target...");
            return;
        }

        Vector2 origin = Gui.GetCursorScreenPosition();
        if (m_presentation.preserveAspectRatio)
        {
            Gui.DrawFilledRectangle(
                origin,
                origin + available,
                Gui.ToPackedColor(new Vector4(0f, 0f, 0f, EditorPalette.C_OPACITY_OPAQUE)),
                0
            );
        }

        Gui.SetCursorScreenPosition(origin + layout.offset);
        m_rendering.Draw(output, layout.size);
        Gui.SetCursorScreenPosition(origin);
        Gui.Dummy(available);
    }

    /// <summary>
    /// Acquires resources for the visible panel interval.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnOpen(EditorContext context)
    {
        _ = context;
        ApplyEditorSettings(m_editorSettings);
        RefreshPresentationSettings();
        m_settingsSubscription = m_editorSettings.ListenChanges(ApplyEditorSettings);
    }

    /// <summary>
    /// Releases the resources owned by the visible panel interval.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnClose(EditorContext context)
    {
        _ = context;
        m_settingsSubscription?.Dispose();
        m_settingsSubscription = null;
        m_inputCapture.ReportOutput(C_VIEWPORT_ID, 0, 0, 0);
        m_rendering.Release(C_VIEWPORT_ID);
        m_presentationRevision = -1;
    }

    private void ApplyEditorSettings(EditorSettings settings) => m_backgroundColor = GameViewBackgroundSetting.Read(settings);

    private void RefreshPresentationSettings()
    {
        if (m_presentationRevision == m_projectSettings.revision)
        {
            return;
        }
        m_presentation = m_projectSettings.Get<GamePresentationSettings>(GamePresentationSettings.settingID);
        m_presentationRevision = m_projectSettings.revision;
    }

    private ContentReadScope CreateContentScope() => m_scenePresentation.Capture();

    private void DrawUnavailable(
        Vector2 size,
        string message
    ) {
        Vector2 minimum = Gui.GetCursorScreenPosition();
        Gui.DrawFilledRectangle(minimum, minimum + size, Gui.ToPackedColor(m_backgroundColor), 0);
        Gui.PushStyleColor(ImGuiCol.Text, EditorPalette.textDisabled);
        try
        {
            EditorUI.current.widgets.CenteredWrappedText(message, size, UNAVAILABLE_PADDING);
        }
        finally
        {
            Gui.PopStyleColor();
        }
    }

    private static GameViewportLayout CalculateLayout(
        Vector2 available,
        GamePresentationSettings presentation,
        float framebufferScale
    ) {
        int availableWidth = Math.Max(1, (int)MathF.Floor(available.X));
        int availableHeight = Math.Max(1, (int)MathF.Floor(available.Y));
        GamePresentationViewport viewport = presentation.CalculateViewport(availableWidth, availableHeight);
        return new GameViewportLayout(
            new Vector2(viewport.x, viewport.y),
            new Vector2(viewport.width, viewport.height),
            Math.Max(1, (int)MathF.Ceiling(viewport.width * framebufferScale)),
            Math.Max(1, (int)MathF.Ceiling(viewport.height * framebufferScale))
        );
    }

    private readonly record struct GameViewportLayout(
        Vector2 offset,
        Vector2 size,
        int pixelWidth,
        int pixelHeight
    );
}

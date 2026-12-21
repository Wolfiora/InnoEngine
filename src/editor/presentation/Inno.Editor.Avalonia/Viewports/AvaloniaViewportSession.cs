using System;
using Inno.Core.Input;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Input;
using Inno.Rendering.Runtime;
using Inno.Runtime;

namespace Inno.Editor.Avalonia;

[EditorModule("avalonia.viewports")]
internal sealed class AvaloniaViewportSession : EditorModule
{
    private EditorPlayModeLoop m_loop = null!;
    private IEditorPlayMode m_playMode = null!;
    private EditorViewportInputs m_inputs = null!;
    private EditorRenderingModule m_rendering = null!;
    private ProjectSettingsStore m_settings = null!;
    private long m_settingsRevision = -1;
    private GamePresentationSettings m_presentation = new();

    internal InputSnapshot inputSnapshot => m_loop.inputSnapshot;

    internal bool playing => m_playMode.isPlaying;

    internal bool paused => m_playMode.isPaused;

    internal Guid sessionID => m_loop.sessionID;

    internal long generation => m_loop.generation;

    internal long acknowledgedFrame => m_loop.acknowledgedFrame;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_loop = context.services.Get<EditorPlayModeLoop>();
        m_playMode = context.modules.Get<IEditorPlayMode>();
        m_rendering = context.modules.Get<EditorRenderingModule>();
        m_inputs = context.services.Get<EditorViewportInputs>();
        m_settings = context.services.Get<ProjectSettingsStore>();
    }

    internal (int width, int height)? PresentedSize(string viewportID) => m_loop.GetPresentedSize(viewportID);

    internal void RequestOutput(
        string viewportID,
        int width,
        int height
    ) => m_loop.RequestOutput(viewportID, width, height);

    internal void NavigateScene(
        float panX,
        float panY,
        float zoom,
        float anchorX = 0.5f,
        float anchorY = 0.5f,
        EditorObjectReference? focus = null
    ) => m_loop.NavigateScene(panX, panY, zoom, anchorX, anchorY, focus);

    internal IDisposable CaptureNextGamepadControl(Action<GamepadControl> assign)
        => m_inputs.CaptureNextGamepadControl(assign);

    internal GamePresentationViewport GetGameViewport(
        int width,
        int height
    ) {
        if (m_settingsRevision != m_settings.revision)
        {
            m_presentation = m_settings.Get<GamePresentationSettings>(GamePresentationSettings.settingID);
            m_settingsRevision = m_settings.revision;
        }
        return m_presentation.CalculateViewport(width, height);
    }

    internal RenderOutputInput GetGameInput(
        int width,
        int height
    ) => m_playMode.isPlaying
         ? m_inputs.GetOutputInput(EditorViewportInputs.GAME_VIEW, m_loop.inputSnapshot, width, height)
         : RenderOutputInput.suspended;

    internal void ReportOutput(
        string viewportID,
        ulong generation,
        int width,
        int height,
        ulong? resourceEpoch = null,
        ulong? sequence = null
    ) {
        m_inputs.ReportOutput(viewportID, generation, width, height);
        if (playing)
        {
            m_rendering.ReportPresentation(viewportID, generation, width, height, resourceEpoch, sequence);
        }
    }
}

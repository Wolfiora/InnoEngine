using System;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Rendering.Runtime;
using Inno.Runtime;

namespace Inno.Editor.Avalonia;

[EditorModule("avalonia.viewports")]
internal sealed class AvaloniaViewportSession(
    EditorPlayModeLoop loop,
    IEditorPlayMode playMode,
    EditorViewportInputs inputs,
    ProjectSettingsStore settings
) : EditorModule
{
    private long m_settingsRevision = -1;
    private GamePresentationSettings m_presentation = new();

    internal bool playing => playMode.isPlaying;

    internal Guid sessionID => loop.sessionID;

    internal long generation => loop.generation;

    internal long acknowledgedFrame => loop.acknowledgedFrame;

    internal (int width, int height)? PresentedSize(string viewportID)
        => viewportID == AvaloniaViewport.SCENE_VIEW_ID ? loop.presentedViewports.scene : loop.presentedViewports.game;

    internal void RequestOutput(
        string viewportID,
        int width,
        int height
    ) => loop.RequestOutput(viewportID, width, height);

    internal void NavigateScene(
        float panX,
        float panY,
        float zoom
    ) => loop.NavigateScene(panX, panY, zoom);

    internal GamePresentationViewport GetGameViewport(
        int width,
        int height
    ) {
        if (m_settingsRevision != settings.revision)
        {
            m_presentation = settings.Get<GamePresentationSettings>(GamePresentationSettings.settingID);
            m_settingsRevision = settings.revision;
        }
        return m_presentation.CalculateViewport(width, height);
    }

    internal RenderOutputInput GetGameInput(
        int width,
        int height
    ) => playMode.isPlaying
         ? inputs.GetOutputInput(EditorViewportInputs.GAME_VIEW, loop.inputSnapshot, width, height)
         : RenderOutputInput.suspended;

    internal void ReportOutput(
        string viewportID,
        ulong generation,
        int width,
        int height
    ) => inputs.ReportOutput(viewportID, generation, width, height);
}

using System;
using Inno.Core.Input;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Input;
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

    internal InputSnapshot inputSnapshot => loop.inputSnapshot;

    internal InputActionFrame inputActions => loop.inputActions;

    internal bool usesPlayWorker => loop.execution is not null;

    internal bool playing => playMode.isPlaying;

    internal Guid sessionID => loop.sessionID;

    internal long generation => loop.generation;

    internal long acknowledgedFrame => loop.acknowledgedFrame;

    internal (int width, int height)? presentedSize => loop.presentedSize;

    internal void RequestGameOutput(
        int width,
        int height
    ) => loop.RequestGameOutput(width, height);

    internal IDisposable EnterPresentationScope() => loop.EnterPresentationScope();

    internal IDisposable CaptureNextGamepadControl(Action<GamepadControl> assign)
        => inputs.CaptureNextGamepadControl(assign);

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

    internal void ReportGameOutput(
        ulong generation,
        int width,
        int height
    ) => inputs.ReportOutput(EditorViewportInputs.GAME_VIEW, generation, width, height);
}

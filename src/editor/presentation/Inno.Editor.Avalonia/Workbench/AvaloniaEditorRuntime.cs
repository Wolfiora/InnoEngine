using System;
using Avalonia.Controls;
using Inno.Core.Events;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Presents an active interaction runtime in an Avalonia workbench.
/// </summary>
public sealed class AvaloniaEditorRuntime : EditorPresentationRuntime
{
    private readonly EditorInteractionRuntime m_runtime;
    private readonly AvaloniaViewport m_sceneView;
    private readonly AvaloniaViewport m_gameView;
    private bool m_connected;

    internal AvaloniaEditorRuntime(
        EditorInteractionRuntime runtime,
        AvaloniaPresentationContext presentation,
        AvaloniaProjectPicker projects
    ) : base((runtime ?? throw new ArgumentNullException(nameof(runtime))).context)
    {
        m_runtime = runtime;
        m_sceneView = new AvaloniaViewport(runtime.interactions, presentation, AvaloniaViewport.SCENE_VIEW_ID);
        m_gameView = new AvaloniaViewport(runtime.interactions, presentation, EditorViewportInputs.GAME_VIEW);
        this.workbench = new EditorWorkbench(runtime.context, runtime.interactions, m_sceneView, m_gameView, presentation, projects);
    }

    /// <summary>
    /// Gets the visual root to attach to the Editor window.
    /// </summary>
    public Control view => workbench;

    /// <inheritdoc/>
    public override void Start()
    {
        m_runtime.Start();
        if (!m_connected)
        {
            workbench.Connect();
            m_connected = true;
        }
    }

    /// <inheritdoc/>
    public override void Update(EditorFrame frame) => m_runtime.Update(frame);

    /// <inheritdoc/>
    public override void PrepareFrame() {}

    /// <inheritdoc/>
    public override void Draw()
    {
        workbench.Advance(context, m_runtime.panels, m_runtime.modals);
        m_sceneView.Advance(context.frame.deltaTime);
        m_gameView.Advance(context.frame.deltaTime);
    }

    /// <inheritdoc/>
    public override void HandleKeyPressed(KeyPressedEvent keyEvent) => m_runtime.HandleKeyPressed(keyEvent);

    /// <inheritdoc/>
    public override void PrepareShutdown()
    {
        DisconnectWorkbench();
        m_runtime.PrepareShutdown();
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        DisconnectWorkbench();
        m_runtime.Dispose();
    }

    internal EditorWorkbench workbench { get; }

    private void DisconnectWorkbench()
    {
        if (m_connected)
        {
            m_sceneView.CancelInteraction();
            workbench.Disconnect();
            m_connected = false;
        }
    }
}

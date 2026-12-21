using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Inno.Adapter.Presentation;
using Inno.Core.Events;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Presents an active interaction runtime in an Avalonia workbench.
/// </summary>
public sealed class AvaloniaEditorRuntime : EditorPresentationRuntime
{
    private readonly EditorInteractionRuntime m_runtime;
    private readonly EditorWorkbench m_workbench;
    private readonly AvaloniaViewport m_sceneView;
    private readonly AvaloniaViewport m_gameView;
    private bool m_connected;

    private AvaloniaEditorRuntime(
        EditorInteractionRuntime runtime,
        AvaloniaPresentationContext presentation,
        AvaloniaProjectPicker projects
    ) : base((runtime ?? throw new ArgumentNullException(nameof(runtime))).context)
    {
        m_runtime = runtime;
        m_sceneView = new AvaloniaViewport(runtime.interactions, presentation, AvaloniaViewport.SCENE_VIEW_ID);
        m_gameView = new AvaloniaViewport(runtime.interactions, presentation, EditorViewportInputs.GAME_VIEW);
        m_workbench = new EditorWorkbench(runtime.context, runtime.interactions, m_sceneView, m_gameView, presentation, projects);
    }

    /// <summary>
    /// Gets the visual root to attach to the Editor window.
    /// </summary>
    public Control view => m_workbench;

    /// <inheritdoc/>
    public override void Start()
    {
        m_runtime.Start();
        if (!m_connected)
        {
            m_workbench.Connect();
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
        m_workbench.Advance(context, m_runtime.panels, m_runtime.modals);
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

    /// <summary>
    /// Creates and mounts the workbench for the current Editor window.
    /// </summary>
    /// <param name="presentation">
    /// The platform-owned Avalonia presentation context.
    /// </param>
    /// <param name="createRuntime">
    /// Creates the shared Editor interaction runtime with the presentation's services.
    /// </param>
    /// <param name="switchProject">
    /// Opens a project independently and completes when ready. A null callback disables the project picker.
    /// </param>
    /// <returns>
    /// The presentation runtime owned by the Editor session.
    /// </returns>
    public static AvaloniaEditorRuntime Create(
        IPresentationContext presentation,
        Func<IEnumerable<object>, EditorInteractionRuntime> createRuntime,
        Func<string, CancellationToken, Task>? switchProject = null
    ) {
        ArgumentNullException.ThrowIfNull(createRuntime);
        if (presentation is not AvaloniaPresentationContext context)
        {
            throw new ArgumentException("The workbench requires an Avalonia desktop presentation.", nameof(presentation));
        }
        var projects = new AvaloniaProjectPicker(context.window, switchProject is not null);
        var launcher = new EditorProjectLauncher(switchProject, context.window.RequestClose);
        EditorWorkbench? mounted = null;
        EditorInteractionRuntime? runtime = null;
        Func<EditorWorkbench> workbench = () => (
            mounted
            ?? throw new InvalidOperationException("The Avalonia workbench is not constructed.")
        );
        var previews = new AvaloniaPreviewControls(context, () => (
            runtime?.interactions ?? throw new InvalidOperationException("The Avalonia workbench is not constructed.")
        ));
        runtime = createRuntime([launcher, projects, workbench, previews, context.theme]);
        try
        {
            var editor = new AvaloniaEditorRuntime(runtime, context, projects);
            mounted = editor.m_workbench;
            context.Mount(mounted);
            return editor;
        }
        catch
        {
            runtime.Dispose();
            throw;
        }
    }

    private void DisconnectWorkbench()
    {
        if (m_connected)
        {
            m_sceneView.CancelInteraction();
            m_workbench.Disconnect();
            m_connected = false;
        }
    }
}

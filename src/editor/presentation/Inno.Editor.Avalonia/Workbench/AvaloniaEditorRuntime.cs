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
        Func<IEnumerable<object>, IReadOnlyList<EditorModuleRegistration>, EditorInteractionRuntime> createRuntime,
        Func<string, CancellationToken, Task>? switchProject = null
    ) {
        ArgumentNullException.ThrowIfNull(createRuntime);
        if (presentation is not AvaloniaPresentationContext context)
        {
            throw new ArgumentException("The workbench requires an Avalonia desktop presentation.", nameof(presentation));
        }
        var projects = new AvaloniaProjectPicker(context.window, switchProject);
        EditorWorkbench? mounted = null;
        EditorInteractionRuntime? runtime = null;
        Func<EditorWorkbench> workbench = () => (
            mounted
            ?? throw new InvalidOperationException("The Avalonia workbench is not constructed.")
        );
        var previews = new AvaloniaPreviewControls(context, () => (
            runtime?.interactions ?? throw new InvalidOperationException("The Avalonia workbench is not constructed.")
        ));
        runtime = createRuntime(
            [
                projects,
                workbench,
                previews,
                context.theme,
                new Inno.Editor.Scene.SceneDocumentStore(),
                new Inno.Editor.Graph.GraphDocumentStore()
            ],
            [
                EditorModuleRegistration.Create(static () => new Inno.Editor.Animation.AnimationDocuments()),
                ..Inno.Editor.Assets.AssetsModuleRegistrations.modules,
                EditorModuleRegistration.Create(static () => new Inno.Editor.Assets.AssetEditingModule()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Assets.AssetFallbackInspection()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Assets.AssetImportSettingsEdits()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Assets.AssetSampleImportModule()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Assets.DataAssetDocuments()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Assets.EditorModuleConfiguration()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Avalonia.AvaloniaConsoleSource()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Avalonia.AvaloniaShaderCompilation()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Avalonia.AvaloniaViewRetirement()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Avalonia.AvaloniaViewportSession()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Avalonia.EditorTypeIcons()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Exporting.BuildSettingsEdits()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Exporting.EditorExportService()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Exporting.ExportWindowModule()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Graph.GraphEditorModule()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Icons.EditorTypeIconCatalog()),
                ..Inno.Editor.PlayMode.PlayModeModuleRegistrations.modules,
                EditorModuleRegistration.Create(static () => new Inno.Editor.Rendering.EditorRenderingModule()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Rendering.PipelineDocuments()),
                ..Inno.Editor.Scene.SceneModuleRegistrations.modules,
                ..Inno.Editor.Scripting.ScriptingModuleRegistrations.modules,
                EditorModuleRegistration.Create(static () => new Inno.Editor.Settings.EditorSettings()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Settings.ProjectSettingsEditor()),
                ..Inno.Editor.SettingsEditing.SettingsModuleRegistrations.modules,
                EditorModuleRegistration.Create(static () => new Inno.Editor.Shaders.MaterialDocuments()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Shaders.ShaderDocuments()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Shaders.ShaderFunctionDocuments()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Shaders.ShaderGraphDefinitions()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Shaders.ShaderPreviewProviders())
            ]
        );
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

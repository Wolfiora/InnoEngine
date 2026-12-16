using System;
using System.Collections.Immutable;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;
using Inno.References;
using Inno.Rendering;
using Inno.Rendering.Runtime;

using ViewportVector = System.Numerics.Vector2;

namespace Inno.Editor.Rendering;

/// <summary>
/// Resolves viewport contributors inside their execution generation, without exposing Editor documents.
/// </summary>
public sealed class EditorExecutionViewport : IDisposable
{
    private static readonly EditorViewportKindID GAME = new("inno.editor.viewport.game");
    private static readonly EditorViewportKindID SCENE = new("inno.editor.viewport.scene");

    private readonly EditorViewportContributorRegistry m_registry;
    private readonly EditorViewportNavigationState m_game = new();
    private readonly EditorViewportNavigationState m_scene = new();
    private readonly EditorViewportNavigation m_sceneNavigation = new();

    private readonly EditorViewportNavigationProfile m_sceneProfile = new(
        new EditorViewportNavigationProfileID("inno.editor.navigation.execution-scene"),
        EditorViewportNavigationCapabilities.Planar,
        EditorViewportNavigationMode.Planar
    );

    /// <summary>
    /// Creates a viewport owner for the execution worker's loaded modules.
    /// </summary>
    /// <param name="types">
    /// The worker's active type catalog.
    /// </param>
    public EditorExecutionViewport(TypeCatalog types)
    {
        m_registry = new EditorViewportContributorRegistry(types);
    }

    /// <summary>
    /// Gets the detached hit regions from the most recent Scene submission.
    /// A default array means the contributor did not supply a bounded hit sample.
    /// </summary>
    public ImmutableArray<EditorViewportPickRegion> sceneRegions { get; private set; }

    /// <summary>
    /// Checks whether the generation declares a contributor for the requested viewport.
    /// </summary>
    /// <param name="scene">
    /// Whether the viewport is the Scene view rather than Game.
    /// </param>
    /// <returns>
    /// Whether at least one matching contributor is registered.
    /// </returns>
    public bool HasContributors(bool scene) => m_registry.contributors.byKind.ContainsKey(scene ? SCENE : GAME);

    /// <summary>
    /// Applies a camera gesture to the initialized worker Scene view only.
    /// </summary>
    /// <param name="pan">
    /// Drag relative to viewport height.
    /// </param>
    /// <param name="zoom">
    /// Logical wheel steps centered at the viewport midpoint.
    /// </param>
    public void NavigateScene(
        ViewportVector pan,
        float zoom
    ) {
        if (!m_scene.isInitialized)
        {
            return;
        }
        if (pan != ViewportVector.Zero)
        {
            m_sceneNavigation.Pan(m_scene, pan, 1f);
        }
        if (zoom != 0f)
        {
            m_sceneNavigation.Zoom(m_scene, m_sceneProfile, zoom, new ViewportVector(0.5f), 1f);
        }
    }

    /// <inheritdoc/>
    public void Dispose() => m_registry.Dispose();

    /// <summary>
    /// Submits the applicable contributor for one viewport into the isolated world.
    /// </summary>
    /// <param name="runtime">
    /// The execution device's render runtime.
    /// </param>
    /// <param name="viewportID">
    /// Stable identity of this world output.
    /// </param>
    /// <param name="content">
    /// Content visible to this frame.
    /// </param>
    /// <param name="input">
    /// Input snapshot from the same world.
    /// </param>
    /// <param name="target">
    /// Color target or backbuffer for this frame.
    /// </param>
    /// <param name="size">
    /// Physical extent in pixels.
    /// </param>
    /// <param name="scene">
    /// Whether to build the independent Scene view rather than Game.
    /// </param>
    /// <returns>
    /// Whether a contributor submitted a frame.
    /// </returns>
    public bool TrySubmit(
        RenderHostModule runtime,
        string viewportID,
        ContentReadScope content,
        RenderOutputInput input,
        RenderTarget target,
        (int width, int height) size,
        bool scene
    ) {
        EditorViewportKindID kind = scene ? SCENE : GAME;
        if (!m_registry.contributors.byKind.TryGetValue(kind, out EditorViewportContributorRegistry.Registration[]? entries))
        {
            return false;
        }
        var context = new EditorViewportContext(
            null,
            kind,
            viewportID,
            size.width,
            size.height,
            scene ? m_scene : m_game,
            content,
            new EditorViewportPresentation(Color.DARKGRAY),
            runtime.viewContent,
            runtime.currentFrameIndex,
            input
        );
        EditorViewportContributorRegistry.Registration? selected = null;
        foreach (EditorViewportContributorRegistry.Registration entry in entries)
        {
            if (!entry.contributor.CanContribute(context))
            {
                continue;
            }
            if (selected is not null)
            {
                throw new InvalidOperationException($"Multiple contributors for '{viewportID}' require an explicit composition route.");
            }
            selected = entry;
        }
        if (selected is null)
        {
            return false;
        }
        EditorViewportContribution contribution = selected.contributor.Build(context);
        if (scene)
        {
            const int REGION_LIMIT = 4096;
            sceneRegions = contribution.pickRegions is { Count: <= REGION_LIMIT } regions ? [.. regions] : default;
        }
        runtime.Submit(
            new RenderRequest(
                viewportID + ":" + selected.attribute.id,
                target,
                new RenderViewport(0, 0, size.width, size.height),
                contribution.pipeline,
                contribution.data,
                selected.attribute.order
            )
        );
        return true;
    }
}

using System;
using System.Collections.Immutable;
using Inno.Core.Identity;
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
    private readonly EditorGizmoProviderRegistry m_gizmos;
    private readonly EditorViewportNavigationState m_game = new();
    private readonly EditorViewportNavigationState m_scene = new();
    private readonly EditorViewportNavigation m_sceneNavigation = new();

    /// <summary>
    /// Creates a viewport owner for the execution worker's loaded modules.
    /// </summary>
    /// <param name="types">
    /// The worker's active type catalog.
    /// </param>
    public EditorExecutionViewport(TypeCatalog types)
    {
        m_registry = new EditorViewportContributorRegistry(types);
        m_gizmos = new EditorGizmoProviderRegistry(types);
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

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            m_gizmos.Dispose();
        }
        finally
        {
            m_registry.Dispose();
        }
    }

    /// <summary>
    /// Submits the applicable contributor for one viewport into the isolated world.
    /// </summary>
    /// <param name="renderer">
    /// The execution device's renderer.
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
    /// <param name="gesture">
    /// Scene drag relative to image height, wheel steps, normalized zoom anchor and the live target to frame.
    /// Only the current Scene submission may consume this request.
    /// </param>
    /// <param name="document">
    /// Optional isolated Edit snapshot. Its camera and hit data stay separate from Play.
    /// </param>
    /// <returns>
    /// Whether a contributor submitted a frame.
    /// </returns>
    public bool TrySubmit(
        Renderer renderer,
        string viewportID,
        ContentReadScope content,
        RenderOutputInput input,
        RenderTarget target,
        (int width, int height) size,
        bool scene,
        (ViewportVector pan, float zoom, ViewportVector anchor, IdentityObject? focus) gesture = default,
        EditorDocumentView? document = null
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
            document is not null ? document.navigation ?? new EditorViewportNavigationState() : scene ? m_scene : m_game,
            content,
            document?.presentation ?? new EditorViewportPresentation(Color.DARKGRAY),
            renderer.viewContent,
            renderer.currentFrameIndex,
            input
        )
        {
            selectedTarget = scene ? gesture.focus : null
        };
        // Several submissions can be needed to obtain the first readable image for a single request.
        document?.BeginSubmission();
        EditorViewportContributorRegistry.Registration? selected = null;
        foreach (EditorViewportContributorRegistry.Registration entry in entries)
        {
            if (!entry.contributor.CanContribute(context))
            {
                continue;
            }
            if (scene)
            {
                document?.AddMode(entry.attribute);
                if (selected is not null && (selected.attribute.id == document?.requestedMode
                                             || entry.attribute.id != document?.requestedMode
                                                && entry.attribute.controllerPriority <= selected.attribute.controllerPriority)
                ) {
                    continue;
                }
            }
            else if (selected is not null)
            {
                throw new InvalidOperationException($"Multiple contributors for '{viewportID}' require an explicit composition route.");
            }
            selected = entry;
        }
        if (selected is null)
        {
            return false;
        }
        EditorViewportNavigationProfile? profile = null;
        if (scene && document is not null)
        {
            profile = selected.contributor.ConfigureNavigation(context);
        }
        else if (scene && (gesture.pan != ViewportVector.Zero || gesture.zoom != 0f || gesture.focus is not null))
        {
            profile = selected.contributor.ConfigureNavigation(context);
            if (gesture.focus is not null && profile.focusBounds is { } bounds
                && profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.FrameSelection)
            ) {
                m_sceneNavigation.Frame(m_scene, profile, bounds);
            }
            if (gesture.pan != ViewportVector.Zero && profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.Pan))
            {
                m_sceneNavigation.Pan(m_scene, gesture.pan, 1f);
            }
            if (gesture.zoom != 0f && profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.Zoom))
            {
                m_sceneNavigation.Zoom(m_scene, profile, gesture.zoom, gesture.anchor, (float)size.width / size.height);
            }
        }
        EditorViewportContribution contribution = selected.contributor.Build(context);
        if (document is not null)
        {
            document.contributor = selected.attribute.id;
        }
        if (scene)
        {
            const int REGION_LIMIT = 4096;
            sceneRegions = contribution.pickRegions is { Count: <= REGION_LIMIT } regions ? [.. regions] : default;
            if (document is not null)
            {
                var gizmos = new EditorGizmoFrame();
                var gizmoContext = new EditorGizmoContext(
                    content,
                    context.selectedTarget?.identity.runtimeIdentity,
                    size.width,
                    size.height
                );
                foreach (EditorGizmoProviderRegistry.Registration provider in m_gizmos.providers.registrations)
                {
                    provider.provider.Collect(gizmoContext, gizmos);
                }
                document.Complete(context.navigation, profile!, contribution.manipulationSpace, sceneRegions, gizmos, contribution.tools);
            }
        }
        renderer.Submit(
            new RenderRequest(
                viewportID + ":" + selected.attribute.id,
                target,
                new RenderViewport(0, 0, size.width, size.height),
                contribution.pipeline,
                contribution.data,
                selected.attribute.order
            ),
            replaceQueued: false,
            outputID: viewportID
        );
        return true;
    }
}

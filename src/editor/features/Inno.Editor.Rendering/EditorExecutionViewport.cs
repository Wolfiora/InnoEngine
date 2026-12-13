using System;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;
using Inno.References;
using Inno.Rendering;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Rendering;

/// <summary>
/// Resolves project Game contributors inside their execution generation, without exposing Editor documents.
/// </summary>
public sealed class EditorExecutionViewport : IDisposable
{
    private static readonly EditorViewportKindID GAME = new("inno.editor.viewport.game");

    private readonly EditorViewportContributorRegistry m_registry;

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
    /// Gets whether the generation declares a Game viewport provider.
    /// </summary>
    public bool available => m_registry.contributors.byKind.ContainsKey(GAME);

    /// <inheritdoc/>
    public void Dispose() => m_registry.Dispose();

    /// <summary>
    /// Submits the applicable Game contributor for one isolated world.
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
    /// <returns>
    /// Whether a contributor submitted a frame.
    /// </returns>
    public bool TrySubmit(
        RenderRuntime runtime,
        string viewportID,
        ContentReadScope content,
        RenderOutputInput input,
        RenderTarget target,
        (int width, int height) size
    ) {
        if (!m_registry.contributors.byKind.TryGetValue(GAME, out EditorViewportContributorRegistry.Registration[]? entries))
        {
            return false;
        }
        var context = new EditorViewportContext(
            null,
            GAME,
            viewportID,
            size.width,
            size.height,
            new EditorViewportNavigationState(),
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
                throw new InvalidOperationException("Multiple Game contributors require an explicit composition route.");
            }
            selected = entry;
        }
        if (selected is null)
        {
            return false;
        }
        EditorViewportContribution contribution = selected.contributor.Build(context);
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

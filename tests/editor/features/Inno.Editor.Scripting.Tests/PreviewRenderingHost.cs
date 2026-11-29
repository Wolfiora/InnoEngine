using System.Collections.Generic;
using System.Numerics;
using Inno.Editor.Rendering;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Scripting.Tests;

public sealed class PreviewRenderingHost : IEditorRenderingHost, IViewContentCollector
{
    public List<string> released { get; } = [];
    public List<string> submitted { get; } = [];
    public IViewContentCollector viewContent => this;
    public ulong currentFrameIndex => 0;

    public IReadOnlyList<ViewContentItem> Collect(ViewContentContext context) => [];

    public EditorViewportOutput Submit(EditorViewportComposition composition)
    {
        submitted.Add(composition.viewportID);
        return new EditorViewportOutput(composition.viewportID, default, composition.pixelWidth, composition.pixelHeight);
    }

    public bool TryGetPreview(
        EditorViewportOutput output,
        out EditorPreviewHandle handle
    ) {
        handle = new EditorPreviewHandle(1, 1, output.pixelWidth, output.pixelHeight);
        return submitted.Contains(output.viewportID) && !released.Contains(output.viewportID);
    }

    public void Draw(
        EditorViewportOutput output,
        Vector2 logicalSize
    ) {}

    public void Release(string viewportID) => released.Add(viewportID);

    public void ReleaseAll() {}
}

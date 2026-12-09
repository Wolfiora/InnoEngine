using Inno.Core.Graphs;
using Inno.Editor.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed record ShaderGraphInspectionTarget(
    ShaderInspectionSelection selection,
    GraphEdgeID? edge
);

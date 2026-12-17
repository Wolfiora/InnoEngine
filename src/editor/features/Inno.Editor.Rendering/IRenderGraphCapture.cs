using System.Threading.Tasks;
using Inno.Rendering;

namespace Inno.Editor.Rendering;

/// <summary>
/// Optional Editor rendering host capability for inspecting the next compiled frame.
/// </summary>
public interface IRenderGraphCapture
{
    /// <summary>
    /// Gets the last completed snapshot for this workspace, or null before its first capture.
    /// </summary>
    RenderGraphSnapshot? latestGraphCapture { get; }

    /// <summary>
    /// Requests a detached graph snapshot from the Editor's render runtime.
    /// </summary>
    /// <returns>
    /// A task completed after the runtime submits the next final graph, or when compilation produces diagnostics without a graph.
    /// </returns>
    Task<RenderGraphSnapshot> CaptureGraphAsync();
}

using System.Threading;
using System.Threading.Tasks;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Routes generation-bound editing separately from the import workload.
/// </summary>
public interface IAssetEditorSource
{
    /// <summary>
    /// Requests one page from the active worker.
    /// </summary>
    /// <param name="request">
    /// Detached source and input.
    /// </param>
    /// <param name="cancellationToken">
    /// Signals retirement of the document view.
    /// </param>
    /// <returns>
    /// An immutable presentation with no worker references.
    /// </returns>
    Task<AssetEditorPage> EditAsync(
        AssetEditorRequest request,
        CancellationToken cancellationToken
    );
}

using System.Threading;
using System.Threading.Tasks;
using Inno.Rendering;

namespace Inno.Editor.Hosting.Desktop;

/// <summary>
/// Carries one pending viewport capture from the host into its copy pipeline.
/// </summary>
internal sealed class EditorViewportCapture(
    string viewportID,
    CancellationToken cancellationToken
) {
    internal const string C_RESOURCE_SUFFIX = "/capture";

    internal string viewportID { get; } = viewportID;
    internal CancellationToken cancellationToken { get; } = cancellationToken;
    internal bool copied { get; set; }
    internal int waitedFrames { get; set; }

    internal TaskCompletionSource<RenderTextureReadbackResult> completion { get; } = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    internal PersistentTextureHandle texture { get; set; }
    internal RenderTextureDescriptor? descriptor { get; set; }

    internal void Complete(Task<RenderTextureReadbackResult> readback)
    {
        if (readback.IsCompletedSuccessfully)
        {
            completion.TrySetResult(readback.Result);
        }
        else if (readback.IsCanceled)
        {
            completion.TrySetCanceled();
        }
        else
        {
            completion.TrySetException(readback.Exception!.InnerExceptions);
        }
    }
}

using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Rendering;
using Inno.Rendering;

namespace Inno.Editor.Application;

/// <summary>
/// Carries one pending viewport capture from the host into its copy pipeline.
/// </summary>
internal sealed class EditorViewportCapture(
    EditorViewportOutput output,
    CancellationToken cancellationToken
) {
    internal const string C_RESOURCE_SUFFIX = "/capture";

    internal EditorViewportOutput output { get; } = output;
    internal string viewportID => output.viewportID;
    internal CancellationToken cancellationToken { get; } = cancellationToken;
    internal ulong? copiedFrame { get; set; }
    internal int waitedFrames { get; set; }

    internal TaskCompletionSource<EditorViewportReadback> completion { get; } = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    internal PersistentTextureHandle texture { get; set; }
    internal RenderTextureDescriptor? descriptor { get; set; }

    internal void Complete(Task<RenderTextureReadbackResult> readback)
    {
        if (readback.IsCompletedSuccessfully)
        {
            completion.TrySetResult(new EditorViewportReadback(output, copiedFrame!.Value, readback.Result));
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

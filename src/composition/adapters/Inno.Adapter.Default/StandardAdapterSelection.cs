using Inno.Adapter.Audio;
using Inno.Adapter.Input;
using Inno.Adapter.Platform;
using Inno.Adapter.Rendering;
using Inno.Adapter.Storage;
using Inno.Adapter.Text;
using Inno.Adapter.UI;

namespace Inno.Adapter.Default;

/// <summary>
/// Explicitly selects the shared backends shipped by the standard runtime composition.
/// </summary>
public sealed class StandardAdapterSelection
{
    /// <summary>
    /// Creates a complete selection while leaving the location-dependent storage choice to the product.
    /// </summary>
    /// <param name="storage">
    /// The storage implementation explicitly registered by the product.
    /// </param>
    /// <returns>
    /// A fully assigned standard selection; its catalog must still be validated before creating resources.
    /// </returns>
    public AdapterSelection Create(StorageBackendID storage)
        => new()
    {
        platform = new PlatformBackendID(PlatformBackendID.SDL3),
        input = new InputBackendID(InputBackendID.EVENTS),
        storage = storage,
        rendering = new RenderingBackendID(RenderingBackendID.BGFX),
        audio = new AudioBackendID(AudioBackendID.MINI_AUDIO),
        text = new TextBackendID(TextBackendID.FREE_TYPE_HARF_BUZZ),
        ui = new UIBackendID(UIBackendID.RML_UI)
    };
}

using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace Inno.Player.BrowserWasm32;

internal sealed partial class BrowserWasm32Bridge
{
    private BrowserWasm32Bridge() {}

    [JSImport("host.baseUrl", "browser-player.js")]
    internal static partial string GetBaseUrl();

    [JSImport("host.canStartPlayback", "browser-player.js")]
    internal static partial bool CanStartPlayback();

    [JSImport("host.nextFrame", "browser-player.js")]
    internal static partial Task WaitForFrame();

    [JSImport("host.cancelFrame", "browser-player.js")]
    internal static partial void CancelFrame();

    [JSImport("host.status", "browser-player.js")]
    internal static partial void SetStatus(string message);

    [JSImport("host.error", "browser-player.js")]
    internal static partial void SetError(string message);
}

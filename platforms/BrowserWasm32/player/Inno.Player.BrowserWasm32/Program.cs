using System.Threading.Tasks;

namespace Inno.Player.BrowserWasm32;

internal sealed class Program
{
    private Program() {}

    private static Task<int> Main(string[] arguments)
    {
        var player = new BrowserWasm32PlayerComposition();
        return player.RunAsync(arguments);
    }
}

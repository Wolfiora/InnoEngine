namespace Inno.Player.WindowsX64;

internal sealed class Program
{
    private Program() {}

    private static int Main(string[] arguments)
    {
        var player = new WindowsX64PlayerComposition();
        return player.Run(arguments);
    }
}

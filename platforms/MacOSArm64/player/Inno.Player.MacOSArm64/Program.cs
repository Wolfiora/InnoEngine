namespace Inno.Player.MacOSArm64;

internal static class Program
{
    private static int Main(string[] arguments)
    {
        var player = new MacOSArm64PlayerComposition();
        return player.Run(arguments);
    }
}

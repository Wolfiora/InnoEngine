namespace Inno.Player.MacOSArm64;

internal sealed class Program
{
    private Program() {}

    private static int Main(string[] arguments)
    {
        var player = new MacOSArm64PlayerComposition();
        return player.Run(arguments);
    }
}

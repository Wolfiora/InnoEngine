namespace Inno.Core.Serialization.Tests;

internal readonly struct CaptureGetterStruct
{
    public int value
    {
        get => 1;
        set {}
    }
}

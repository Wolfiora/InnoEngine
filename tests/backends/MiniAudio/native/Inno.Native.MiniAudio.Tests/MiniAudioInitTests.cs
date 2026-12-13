using System.Runtime.InteropServices;
using Xunit;
using Xunit.Abstractions;

namespace Inno.Native.MiniAudio.Tests;

public sealed class MiniAudioInitTests
{
    private readonly ITestOutputHelper m_output;

    public MiniAudioInitTests(ITestOutputHelper output)
    {
        m_output = output;
    }

    [Fact]
    public unsafe void VersionLoadsTheCompleteNativeFunctionTable()
    {
        using var module = new MiniAudioNativeModule();
        uint major = 0;
        uint minor = 0;
        uint revision = 0;

        module.context.Raw.Version(&major, &minor, &revision);
        string? version = Marshal.PtrToStringUTF8((nint)module.context.Raw.VersionString());

        m_output.WriteLine($"miniaudio version: {version}");
        Assert.Equal((uint)0, major);
        Assert.Equal((uint)11, minor);
        Assert.Equal((uint)25, revision);
        Assert.Equal("0.11.25", version);
    }

    [Fact]
    public unsafe void EngineInitializesWithoutAnAudioDevice()
    {
        using var module = new MiniAudioNativeModule();
        MaEngineConfig config = module.context.EngineConfigInit();
        config.NoDevice = 1;
        config.Channels = 2;
        config.SampleRate = 48_000;
        MaEngine engine = default;

        MaResult result = module.context.Raw.EngineInit(&config, &engine);
        Assert.Equal(MaResult.MA_SUCCESS, result);

        module.context.Raw.EngineUninit(&engine);
    }
}

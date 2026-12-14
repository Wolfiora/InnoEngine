using System;
using Xunit;
using Inno.Native.Bgfx;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

public sealed class BgfxInitTests
{
    [Fact]
    public unsafe void InitAndShutdownShouldSucceed()
    {
        using var module = new BgfxNativeModule();
        bgfxContext native = module.context;
        bgfx.Init init;
        native.Raw.init_ctor(&init);
        init.type = bgfx.RendererType.Noop;
        init.resolution.width = 1;
        init.resolution.height = 1;

        bool ok = native.Raw.init(&init) != 0;
        Assert.True(ok);
        try
        {
            Assert.True(native.Raw.get_caps() is not null);
            Assert.Equal(bgfx.RendererType.Noop, native.get_renderer_type());
        }
        finally
        {
            native.shutdown();
        }
    }
}

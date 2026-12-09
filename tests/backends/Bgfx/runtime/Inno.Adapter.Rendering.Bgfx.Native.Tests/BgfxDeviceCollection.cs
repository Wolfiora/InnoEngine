using Xunit;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

[CollectionDefinition(NAME, DisableParallelization = true)]
public sealed class BgfxDeviceCollection : ICollectionFixture<BgfxDeviceFixture>
{
    public const string NAME = "BGFX device";
}

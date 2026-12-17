using Xunit;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

[CollectionDefinition(BgfxDeviceFixture.COLLECTION, DisableParallelization = true)]
public sealed class BgfxDeviceCollection : ICollectionFixture<BgfxDeviceFixture>;

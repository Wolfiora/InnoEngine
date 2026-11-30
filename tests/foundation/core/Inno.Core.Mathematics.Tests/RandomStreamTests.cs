using System;
using Xunit;

namespace Inno.Core.Mathematics.Tests;

public sealed class RandomStreamTests
{
    [Theory]
    [InlineData(int.MinValue, 0x3F6F_D76A, -12, -1_971_519_667, 0x3EFF_0A38, 344_509_059, 0x3EF4_9F3C)]
    [InlineData(-1, 0x3D9D_EDF0, 2, 584_602_150, 0x3ED1_53B6, 5_116_152, 0x3DCF_E5C8)]
    [InlineData(0, 0x3F5E_C904, 4, 729_273_185, 0x3F43_E164, 388_327_990, 0x3EC1_BD40)]
    [InlineData(7, 0x3ED6_B51C, -4, 845_317_193, 0x3F55_EB7F, 519_264_241, 0x3E77_31C4)]
    [InlineData(int.MaxValue, 0x3EFB_9B36, 9, 778_602_298, 0x3F3E_DCC7, 996_767_468, 0x3E59_DD80)]
    public void MixedDrawsMatchPreExtractionSequence(
        int seed,
        int firstFloat,
        int smallRange,
        int fullRange,
        int secondFloat,
        int largeRange,
        int thirdFloat
    ) {
        var stream = new RandomStream(seed);
        Assert.Equal(firstFloat, BitConverter.SingleToInt32Bits(stream.NextSingle()));
        Assert.Equal(smallRange, stream.NextInt32(-15, 17));
        Assert.Equal(fullRange, stream.NextInt32(int.MinValue, int.MaxValue));
        Assert.Equal(secondFloat, BitConverter.SingleToInt32Bits(stream.NextSingle()));
        Assert.Equal(largeRange, stream.NextInt32(0, 1_073_741_825));
        Assert.Equal(thirdFloat, BitConverter.SingleToInt32Bits(stream.NextSingle()));
    }

    [Fact]
    public void EmptyAndInvalidRangesDoNotAdvanceStream()
    {
        var stream = new RandomStream(5);
        var untouched = new RandomStream(5);
        Assert.Equal(int.MaxValue, stream.NextInt32(int.MaxValue, int.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.NextInt32(1, 0));
        Assert.Equal(untouched.NextSingle(), stream.NextSingle());
    }
}

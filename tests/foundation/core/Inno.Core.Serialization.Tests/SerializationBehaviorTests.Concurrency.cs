using System;
using System.Threading.Tasks;
using Xunit;

namespace Inno.Core.Serialization.Tests;

public sealed partial class SerializationBehaviorTests
{
    [Fact]
    public void ConcurrentCapturedOperationsPublishOneConverterAndRetireItAfterTheLastLease()
    {
        using var probe = new ConcurrentCaptureProbe();
        using SerializationGeneration generation = m_serialization.CaptureGeneration();
        var scalar = new DefaultSample { count = 73, name = "Pinned" };
        byte[] expected = generation.Serialize(scalar);

        Parallel.For(0, 256, new ParallelOptions { MaxDegreeOfParallelism = 8 }, index =>
        {
            var value = new ConcurrentCaptureValue(index);
            byte[] bytes = generation.Serialize(value);
            Assert.Equal(index, generation.Deserialize<ConcurrentCaptureValue>(bytes).count);
            Assert.Equal(expected, generation.Serialize(scalar));
        });

        Assert.Equal(1, probe.constructions);
        m_serialization.Dispose();
        Assert.Equal(0, probe.disposals);
        Assert.Equal(expected, generation.Serialize(scalar));
        generation.Dispose();
        Assert.Equal(1, probe.disposals);
        Assert.Throws<ObjectDisposedException>(() => generation.Serialize(scalar));
    }
}

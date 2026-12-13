using System;
using Xunit;
using Inno.Adapter.Serialization.DotNet;

namespace Inno.Core.Serialization.Tests;

public sealed class ReflectionSerializationMetadataSourceTests
{
    [Theory]
    [InlineData(typeof(DefaultSample))]
    [InlineData(typeof(StructSample))]
    public void ReflectedAccessorsAreReusedOnlyWithinTheirSource(Type type)
    {
        var first = new ReflectionSerializationMetadataSource();
        var second = new ReflectionSerializationMetadataSource();

        SerializationTypeMetadata metadata = first.GetMetadata(type);
        SerializationTypeMetadata independent = second.GetMetadata(type);

        Assert.Same(metadata, first.GetMetadata(type));
        Assert.NotEmpty(metadata.members);
        Assert.Equal(metadata.members.Count, independent.members.Count);
        for (int index = 0; index < metadata.members.Count; index++)
        {
            Assert.Equal(metadata.members[index].name, independent.members[index].name);
            Assert.NotSame(metadata.members[index], independent.members[index]);
        }
    }
}

using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Execution.Contracts.Tests;

public sealed class ScriptExecutionChannelTests
{
    [Fact]
    public async Task FramesPreserveBoundariesAndDistinguishCleanClosure()
    {
        using var wire = new MemoryStream();
        var channel = new ScriptExecutionChannel(wire, wire);
        await channel.WriteAsync(new byte[] { 1 });
        await channel.WriteAsync(new byte[] { 2, 3 });
        wire.Position = 0;

        Assert.Equal(new byte[] { 1 }, await channel.ReadAsync());
        Assert.Equal(new byte[] { 2, 3 }, await channel.ReadAsync());
        Assert.Null(await channel.ReadAsync());
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task InvalidFrameLengthIsRejectedBeforeReadingAFrameBody(int length)
    {
        var header = new byte[sizeof(int) + 1];
        BinaryPrimitives.WriteInt32LittleEndian(header, length);
        using var wire = new MemoryStream(header);
        var channel = new ScriptExecutionChannel(wire, Stream.Null);

        await Assert.ThrowsAsync<InvalidDataException>(() => channel.ReadAsync().AsTask());
        Assert.Equal(sizeof(int), wire.Position);
    }

    [Fact]
    public async Task PresentationOffersReachTheHostBeforeTheReply()
    {
        using var wire = new MemoryStream();
        var worker = new ScriptExecutionChannel(Stream.Null, wire);
        await worker.WritePresentationAsync(new byte[] { 1, 2 });
        await worker.WriteAsync(new byte[] { 3 });
        wire.Position = 0;

        var host = new ScriptExecutionChannel(wire, Stream.Null);
        var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.ReceivePresentation(payload => received.SetResult(payload.ToArray()));

        Assert.Equal(new byte[] { 1, 2 }, await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(new byte[] { 3 }, await host.ReadAsync());
    }

    [Fact]
    public async Task PartialFrameIsRejectedAsTruncated()
    {
        byte[] bytes = [2, 0, 0, 0, 42];
        using var wire = new MemoryStream(bytes);
        var channel = new ScriptExecutionChannel(wire, Stream.Null);

        await Assert.ThrowsAsync<EndOfStreamException>(() => channel.ReadAsync().AsTask());
    }
}

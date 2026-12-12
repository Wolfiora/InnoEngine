using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Execution.Contracts.Tests;

public sealed class ScriptExecutionFrameTests
{
    [Fact]
    public async Task RoundTripsElapsedTimeAndAcknowledgesCompletion()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await ScriptExecutionFrame.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        await ScriptExecutionFrame.AdvanceAsync(editor, 0.125f, CancellationToken.None);
        request.Position = 0;

        Assert.Equal(
            (ScriptExecutionWorldCommand.Advance, 0.125f),
            await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None)
        );
        Assert.Null(await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None));
    }

    [Fact]
    public async Task DeclinedCaptureLeavesTheChannelReadyForTheNextFrame()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await ScriptExecutionFrame.ReplyToCaptureAsync(worker, null, CancellationToken.None);
        await ScriptExecutionFrame.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        Assert.Null(await ScriptExecutionFrame.CaptureAsync(editor, CancellationToken.None));
        await ScriptExecutionFrame.AdvanceAsync(editor, 0.125f, CancellationToken.None);
        request.Position = 0;

        Assert.Equal((ScriptExecutionWorldCommand.Capture, 0f), await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None));
        Assert.Equal(
            (ScriptExecutionWorldCommand.Advance, 0.125f),
            await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None)
        );
    }

    [Fact]
    public async Task PreparedSceneReplacementCarriesAnOrderedSceneSet()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await ScriptExecutionSceneSet.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        var scenes = new ScriptExecutionSceneSet(Guid.NewGuid(), [new byte[] { 1 }, new byte[] { 2 }]);
        await ScriptExecutionFrame.RestorePreparationAsync(editor, scenes, CancellationToken.None);
        request.Position = 0;

        Assert.Equal(
            (ScriptExecutionWorldCommand.RestorePreparation, 0f),
            await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None)
        );
        ScriptExecutionSceneSet received = Assert.IsType<ScriptExecutionSceneSet>(
            await ScriptExecutionSceneSet.ReceiveAsync(worker, CancellationToken.None)
        );
        Assert.Equal(scenes.activeSceneID, received.activeSceneID);
        Assert.Collection(
            received.scenes,
            scene => Assert.Equal(1, Assert.Single(scene.ToArray())),
            scene => Assert.Equal(2, Assert.Single(scene.ToArray()))
        );
    }

    [Theory]
    [InlineData(-0.125f)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NaN)]
    public async Task RejectsInvalidElapsedTimeOnBothSides(float deltaTime)
    {
        using var request = new MemoryStream();
        var channel = new ScriptExecutionChannel(request, request);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => ScriptExecutionFrame.AdvanceAsync(channel, deltaTime, CancellationToken.None)
        );
        Assert.Equal(0, request.Length);

        var payload = new byte[1 + sizeof(float)];
        payload[0] = 5;
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(1), deltaTime);
        await channel.WriteAsync(payload);
        request.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => ScriptExecutionFrame.ReceiveAsync(channel, CancellationToken.None).AsTask()
        );
    }
}

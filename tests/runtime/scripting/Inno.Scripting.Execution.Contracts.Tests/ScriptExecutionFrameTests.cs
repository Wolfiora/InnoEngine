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
    public async Task WorldStateRoundTripsInSceneOrderAndCanDeclineWithoutClosingTheChannel()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        Guid first = Guid.NewGuid();
        Guid active = Guid.NewGuid();
        await ScriptExecutionFrame.ReplyToStateAsync(worker, null, CancellationToken.None);
        var world = new ScriptExecutionWorldState(7, -3, true, active, [first, active]);
        await ScriptExecutionFrame.ReplyToStateAsync(worker, world, CancellationToken.None);
        response.Position = 0;

        Assert.Null(await ScriptExecutionFrame.ReadStateAsync(editor, CancellationToken.None));
        ScriptExecutionWorldState state = Assert.IsType<ScriptExecutionWorldState>(
            await ScriptExecutionFrame.ReadStateAsync(editor, CancellationToken.None)
        );
        Assert.Equal(7, state.frameCount);
        Assert.Equal(-3, state.randomSeed);
        Assert.True(state.isPaused);
        Assert.Equal(active, state.activeSceneID);
        Assert.Equal([first, active], state.sceneIDs);

        request.Position = 0;
        Assert.Equal(
            (ScriptExecutionWorldCommand.ReadState, 0f, default(ReadOnlyMemory<byte>)),
            await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None)
        );
    }

    [Fact]
    public async Task RejectsInvalidWorldStateOnReceive()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await ScriptExecutionFrame.ReplyToStateAsync(worker, new ScriptExecutionWorldState(0, 0, false, null, []), CancellationToken.None);
        byte[] bytes = response.ToArray();
        const int FRAME_COUNT_OFFSET = sizeof(int) + 1;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(FRAME_COUNT_OFFSET), -1);
        response.Position = 0;
        await response.WriteAsync(bytes);
        response.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ScriptExecutionFrame.ReadStateAsync(editor, CancellationToken.None).AsTask()
        );
    }

    [Fact]
    public async Task RoundTripsOneBoundedInputAndAcknowledgesCompletion()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await ScriptExecutionFrame.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        var input = new byte[ScriptExecutionFrame.INPUT_BYTES_LIMIT];
        input[0] = 42;
        input[^1] = 13;
        await ScriptExecutionFrame.AdvanceAsync(editor, 0.125f, input, CancellationToken.None);
        request.Position = 0;

        (ScriptExecutionWorldCommand command, float deltaTime, ReadOnlyMemory<byte> input)? frame = await ScriptExecutionFrame.ReceiveAsync(
            worker,
            CancellationToken.None
        );
        Assert.NotNull(frame);
        Assert.Equal(ScriptExecutionWorldCommand.Advance, frame.Value.command);
        Assert.Equal(0.125f, frame.Value.deltaTime);
        Assert.Equal(input, frame.Value.input.ToArray());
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
        await ScriptExecutionFrame.AdvanceAsync(editor, 0.125f, default, CancellationToken.None);
        request.Position = 0;

        Assert.Equal(
            (ScriptExecutionWorldCommand.Capture, 0f, default(ReadOnlyMemory<byte>)),
            await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None)
        );
        Assert.Equal(
            (ScriptExecutionWorldCommand.Advance, 0.125f, default(ReadOnlyMemory<byte>)),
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
            (ScriptExecutionWorldCommand.RestorePreparation, 0f, default(ReadOnlyMemory<byte>)),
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
            () => ScriptExecutionFrame.AdvanceAsync(channel, deltaTime, default, CancellationToken.None)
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

    [Fact]
    public async Task RejectsOversizedInputOnBothSides()
    {
        using var request = new MemoryStream();
        var channel = new ScriptExecutionChannel(request, request);
        var input = new byte[ScriptExecutionFrame.INPUT_BYTES_LIMIT + 1];
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => ScriptExecutionFrame.AdvanceAsync(channel, 0.125f, input, CancellationToken.None)
        );
        Assert.Equal(0, request.Length);

        var payload = new byte[1 + sizeof(float) + input.Length];
        payload[0] = 5;
        await channel.WriteAsync(payload);
        request.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => ScriptExecutionFrame.ReceiveAsync(channel, CancellationToken.None).AsTask()
        );
        Assert.Equal(sizeof(int), request.Position);
    }
}

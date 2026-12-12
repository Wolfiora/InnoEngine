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
    public async Task RenderedOutputCarriesTheAuthenticatedIdentityAndDoesNotRequireASecondRequest()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 2);
        byte[] pixels = [5, 10, 250, 255, 33, 99, 166, 255];
        var caret = new ScriptExecutionTextInput(7, 1, 2, 3, 4);
        await ScriptExecutionFrame.ReplyWithOutputAsync(worker, null, null, changed: false, CancellationToken.None);
        await ScriptExecutionFrame.ReplyWithOutputAsync(
            worker,
            new ScriptExecutionRenderedFrame(identity, 1, 2, 1, pixels),
            caret,
            changed: true,
            CancellationToken.None
        );
        response.Position = 0;

        Assert.Equal(
            (false, null, null),
            await ScriptExecutionFrame.AdvanceWithOutputAsync(editor, identity, 0.125f, (2, 1), default, CancellationToken.None)
        );
        (
            bool changed,
            ScriptExecutionRenderedFrame? image,
            ScriptExecutionTextInput? textInput
        ) = await ScriptExecutionFrame.AdvanceWithOutputAsync(
            editor,
            identity,
            0.25f,
            (2, 1),
            new byte[] { 42 },
            CancellationToken.None
        );
        Assert.True(changed);
        Assert.Equal(caret, textInput);
        ScriptExecutionRenderedFrame output = Assert.IsType<ScriptExecutionRenderedFrame>(image);
        Assert.Equal((identity, 1L, 2, 1), (output.identity, output.frameNumber, output.width, output.height));
        Assert.Equal(pixels, output.pixels.ToArray());

        request.Position = 0;
        Assert.Equal(
            (ScriptExecutionWorldCommand.AdvanceWithOutput, 0.125f, default(ReadOnlyMemory<byte>), (2, 1)),
            await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None)
        );
        (
            ScriptExecutionWorldCommand command,
            float deltaTime,
            ReadOnlyMemory<byte> input,
            (int, int) size
        )? received = await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None);
        Assert.NotNull(received);
        Assert.Equal(ScriptExecutionWorldCommand.AdvanceWithOutput, received.Value.command);
        Assert.Equal(0.25f, received.Value.deltaTime);
        Assert.Equal(42, Assert.Single(received.Value.input.ToArray()));
        Assert.Null(await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None));
    }

    [Theory]
    [InlineData(0, 1, 1, 4)]
    [InlineData(1, int.MaxValue, int.MaxValue, 4)]
    [InlineData(1, 1025, 1024, 4)]
    [InlineData(1, 2, 1, 8)]
    [InlineData(1, 1, 1, 3)]
    public async Task RejectsInvalidRenderedFrameMetadataOrPayloadLength(
        long frameNumber,
        int width,
        int height,
        int bytes
    ) {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 2);
        var header = new byte[1 + sizeof(long) + sizeof(int) + sizeof(int)];
        header[0] = 15;
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(1), frameNumber);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1 + sizeof(long)), width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1 + sizeof(long) + sizeof(int)), height);
        await worker.WriteAsync(header);
        await worker.WriteAsync(new byte[bytes]);
        response.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ScriptExecutionFrame.AdvanceWithOutputAsync(editor, identity, 0.125f, (1, 1), default, CancellationToken.None).AsTask()
        );
        long headerLength = sizeof(int) + header.Length;
        Assert.Equal(headerLength + (bytes == 3 ? sizeof(int) : 0), response.Position);
    }

    [Fact]
    public async Task PropertyReadsAreBoundedAndDistinguishJsonNullFromMissing()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        Guid target = Guid.NewGuid();
        byte[] address = ScriptExecutionFrame.CreatePropertyRequest(target, "health");
        Assert.Throws<ArgumentException>(() => ScriptExecutionFrame.CreatePropertyRequest(Guid.Empty, "health"));
        Assert.Throws<ArgumentException>(() => ScriptExecutionFrame.CreatePropertyRequest(target, new string('é', 513)));
        Assert.Throws<InvalidDataException>(() => ScriptExecutionFrame.DecodePropertyRequest(address.AsMemory(0, 16)));
        await ScriptExecutionFrame.ReplyToPropertyAsync(worker, "null", CancellationToken.None);
        await ScriptExecutionFrame.ReplyToPropertyAsync(worker, null, CancellationToken.None);
        response.Position = 0;
        Assert.Equal("null", await ScriptExecutionFrame.ReadPropertyAsync(editor, address, CancellationToken.None));
        Assert.Null(await ScriptExecutionFrame.ReadPropertyAsync(editor, address, CancellationToken.None));
        request.Position = 0;
        for (int index = 0; index < 2; index++)
        {
            (
                ScriptExecutionWorldCommand command,
                float deltaTime,
                ReadOnlyMemory<byte> input,
                (int, int) size
            )? command = await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None);
            Assert.NotNull(command);
            Assert.Equal(ScriptExecutionWorldCommand.ReadProperty, command.Value.command);
            Assert.Equal((target, "health"), ScriptExecutionFrame.DecodePropertyRequest(command.Value.input));
        }
        Assert.Null(await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None));
    }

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
            (ScriptExecutionWorldCommand.ReadState, 0f, default(ReadOnlyMemory<byte>), (0, 0)),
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
        await ScriptExecutionFrame.AcknowledgeAsync(worker, changed: false, CancellationToken.None);
        response.Position = 0;
        var input = new byte[ScriptExecutionFrame.INPUT_BYTES_LIMIT];
        input[0] = 42;
        input[^1] = 13;
        await ScriptExecutionFrame.AdvanceAsync(editor, 0.125f, input, CancellationToken.None);
        request.Position = 0;

        (
            ScriptExecutionWorldCommand command,
            float deltaTime,
            ReadOnlyMemory<byte> input,
            (int, int) size
        )? frame = await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None);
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
        await ScriptExecutionFrame.ReplyToCaptureAsync(worker, null, null, CancellationToken.None);
        await ScriptExecutionFrame.AcknowledgeAsync(worker, changed: false, CancellationToken.None);
        response.Position = 0;
        Assert.Null(await ScriptExecutionFrame.CaptureAsync(editor, null, CancellationToken.None));
        await ScriptExecutionFrame.AdvanceAsync(editor, 0.125f, default, CancellationToken.None);
        request.Position = 0;

        Assert.Equal(
            (ScriptExecutionWorldCommand.Capture, 0f, default(ReadOnlyMemory<byte>), (0, 0)),
            await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None)
        );
        Assert.Equal(
            (ScriptExecutionWorldCommand.Advance, 0.125f, default(ReadOnlyMemory<byte>), (0, 0)),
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
        await ScriptExecutionFrame.RestorePreparationAsync(editor, scenes, null, CancellationToken.None);
        request.Position = 0;

        Assert.Equal(
            (ScriptExecutionWorldCommand.RestorePreparation, 0f, default(ReadOnlyMemory<byte>), (0, 0)),
            await ScriptExecutionFrame.ReceiveAsync(worker, CancellationToken.None)
        );
        ScriptExecutionSceneSet received = Assert.IsType<ScriptExecutionSceneSet>(
            await ScriptExecutionSceneSet.ReceiveAsync(worker, null, CancellationToken.None)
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

        var payload = new byte[1 + sizeof(float) + 2 * sizeof(int)];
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

        var payload = new byte[1 + sizeof(float) + 2 * sizeof(int) + input.Length];
        payload[0] = 5;
        await channel.WriteAsync(payload);
        request.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => ScriptExecutionFrame.ReceiveAsync(channel, CancellationToken.None).AsTask()
        );
        Assert.Equal(sizeof(int), request.Position);
    }
}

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
    private readonly ScriptExecutionFrame m_frames = new();

    [Fact]
    public async Task AuditionUsesAFixedRequestAndRejectsAnOversizedReply()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await worker.WriteAsync(new byte[32 * 1024 + 1]);
        response.Position = 0;
        var command = new byte[17];
        command[0] = 1;
        Assert.True(Guid.NewGuid().TryWriteBytes(command.AsSpan(1)));
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.ExchangeAudioAsync(editor, command, CancellationToken.None).AsTask()
        );
        request.Position = 0;
        (ScriptExecutionWorldCommand received, _, ReadOnlyMemory<byte> input, _) = await m_frames.ReceiveAsync(
            worker,
            CancellationToken.None
        ) ?? throw new InvalidDataException();
        Assert.Equal(ScriptExecutionWorldCommand.AuditionAudio, received);
        Assert.Equal(command, input.ToArray());
    }

    [Fact]
    public async Task InspectorWritesShareTheWorkerBarrierSequenceAndRejectReplays()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var sender = new ScriptExecutionChannel(Stream.Null, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 4);
        var editor = new ScriptExecutionControl(identity);
        var receiver = new ScriptExecutionControl(identity);
        Guid target = Guid.NewGuid();
        byte[] change = [1, 2, 3];

        // Simulate a lost receipt. The completed write must still be fenced against another delivery.
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.InspectObjectAsync(sender, target, change, editor, CancellationToken.None).AsTask()
        );
        request.Position = 0;
        if (await m_frames.ReceiveAsync(worker, CancellationToken.None) is not { } pending)
        {
            throw new InvalidDataException("The expected operation was missing.");
        }
        Assert.Equal(ScriptExecutionWorldCommand.InspectObject, pending.command);
        ReadOnlyMemory<byte> stamp = pending.input;
        var replaced = new ScriptExecutionControl(identity with { generation = 5 });
        var unrelated = new ScriptExecutionControl(identity with { sessionID = Guid.NewGuid() });
        Assert.Throws<InvalidDataException>(() => replaced.AdmitInspection(stamp));
        Assert.Throws<InvalidDataException>(() => unrelated.AdmitInspection(stamp));
        ReadOnlyMemory<byte> admitted = receiver.AdmitInspection(stamp);
        Assert.Equal(target, new Guid(admitted.Span[..16]));
        Assert.Equal(change, admitted[16..].ToArray());
        Assert.Throws<InvalidDataException>(() => receiver.AdmitInspection(stamp));

        await receiver.ReplyAsync(worker, new ScriptExecutionReceipt(6, false, null, null), CancellationToken.None);
        response.Position = 0;
        long boundary = request.Position;
        var late = new ScriptExecutionChannel(response, request);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => editor.ExchangeAsync(late, ScriptExecutionOperation.Step, 4, default, default, CancellationToken.None).AsTask()
        );
        request.Position = boundary;
        if (await m_frames.ReceiveAsync(worker, CancellationToken.None) is not { } step)
        {
            throw new InvalidDataException("The expected operation was missing.");
        }
        Assert.Equal(ScriptExecutionWorldCommand.Control, step.command);
        Assert.Equal(4, receiver.Admit(step.input).frames);
        Assert.Throws<InvalidDataException>(() => receiver.Admit(step.input));
    }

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
        await m_frames.ReplyWithOutputAsync(worker, null, null, changed: false, CancellationToken.None);
        await m_frames.ReplyWithOutputAsync(
            worker,
            new ScriptExecutionRenderedFrame(identity, 1, 2, 1, pixels),
            caret,
            changed: true,
            CancellationToken.None
        );
        response.Position = 0;

        Assert.Equal(
            (false, null, null),
            await m_frames.AdvanceWithOutputAsync(editor, identity, 0.125f, (2, 1), default, CancellationToken.None)
        );
        (
            bool changed,
            ScriptExecutionRenderedFrame? image,
            ScriptExecutionTextInput? textInput
        ) = await m_frames.AdvanceWithOutputAsync(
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
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
        (
            ScriptExecutionWorldCommand command,
            float deltaTime,
            ReadOnlyMemory<byte> input,
            (int, int) size
        )? received = await m_frames.ReceiveAsync(worker, CancellationToken.None);
        Assert.NotNull(received);
        Assert.Equal(ScriptExecutionWorldCommand.AdvanceWithOutput, received.Value.command);
        Assert.Equal(0.25f, received.Value.deltaTime);
        Assert.Equal(42, Assert.Single(received.Value.input.ToArray()));
        Assert.Null(await m_frames.ReceiveAsync(worker, CancellationToken.None));
    }

    [Fact]
    public async Task PreviewRenderTransfersMultipleChunksWithoutTimeOrInputAndKeepsTheNextReplyAligned()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 2);
        var pixels = new byte[1025 * 1024 * 4];
        const int FOUR_MIB = 4 * 1024 * 1024;
        pixels[FOUR_MIB - 1] = 17;
        pixels[FOUR_MIB] = 31;
        pixels[^1] = 42;
        var frame = new ScriptExecutionRenderedFrame(identity, 7, 1025, 1024, pixels);
        await m_frames.ReplyWithOutputAsync(worker, frame, null, false, CancellationToken.None);
        await m_frames.ReplyWithOutputAsync(worker, null, null, false, CancellationToken.None);
        response.Position = 0;

        ScriptExecutionRenderedFrame? result = await m_frames.RenderPreviewAsync(
            editor,
            identity,
            (1025, 1024),
            CancellationToken.None
        );
        Assert.NotNull(result);
        Assert.Equal(identity, result.identity);
        Assert.Equal(7, result.frameNumber);
        Assert.True(result.pixels.Span.SequenceEqual(pixels));
        Assert.Null(await m_frames.RenderPreviewAsync(editor, identity, (1, 1), CancellationToken.None));
        request.Position = 0;
        Assert.Equal(
            (ScriptExecutionWorldCommand.RenderPreview, 0f, default(ReadOnlyMemory<byte>), (1025, 1024)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
        Assert.Equal(
            (ScriptExecutionWorldCommand.RenderPreview, 0f, default(ReadOnlyMemory<byte>), (1, 1)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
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
            () => m_frames.AdvanceWithOutputAsync(editor, identity, 0.125f, (1, 1), default, CancellationToken.None).AsTask()
        );
        long headerLength = sizeof(int) + header.Length;
        Assert.Equal(headerLength + (bytes == 3 ? sizeof(int) : 0), response.Position);
    }

    [Fact]
    public async Task PreviewRenderingRejectsSimulationChangesAndHonorsCancellationBeforeSending()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 2);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => m_frames.RenderPreviewAsync(editor, identity, (1, 1), new CancellationToken(true)).AsTask()
        );
        Assert.Equal(0, request.Length);
        await m_frames.ReplyWithOutputAsync(worker, null, null, changed: true, CancellationToken.None);
        response.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.RenderPreviewAsync(editor, identity, (1, 1), CancellationToken.None).AsTask()
        );
    }

    [Fact]
    public async Task PropertyReadsAreBoundedAndDistinguishJsonNullFromMissing()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        Guid target = Guid.NewGuid();
        byte[] address = m_frames.CreatePropertyRequest(target, "health");
        Assert.Throws<ArgumentException>(() => m_frames.CreatePropertyRequest(Guid.Empty, "health"));
        Assert.Throws<ArgumentException>(() => m_frames.CreatePropertyRequest(target, new string('é', 513)));
        Assert.Throws<InvalidDataException>(() => m_frames.DecodePropertyRequest(address.AsMemory(0, 16)));
        await m_frames.ReplyToPropertyAsync(worker, "null", CancellationToken.None);
        await m_frames.ReplyToPropertyAsync(worker, null, CancellationToken.None);
        response.Position = 0;
        Assert.Equal("null", await m_frames.ReadPropertyAsync(editor, address, CancellationToken.None));
        Assert.Null(await m_frames.ReadPropertyAsync(editor, address, CancellationToken.None));
        request.Position = 0;
        for (int index = 0; index < 2; index++)
        {
            (
                ScriptExecutionWorldCommand command,
                float deltaTime,
                ReadOnlyMemory<byte> input,
                (int, int) size
            )? command = await m_frames.ReceiveAsync(worker, CancellationToken.None);
            Assert.NotNull(command);
            Assert.Equal(ScriptExecutionWorldCommand.ReadProperty, command.Value.command);
            Assert.Equal((target, "health"), m_frames.DecodePropertyRequest(command.Value.input));
        }
        Assert.Null(await m_frames.ReceiveAsync(worker, CancellationToken.None));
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
        await m_frames.ReplyToStateAsync(worker, null, CancellationToken.None);
        var world = new ScriptExecutionWorldState(7, -3, true, active, [first, active]);
        await m_frames.ReplyToStateAsync(worker, world, CancellationToken.None);
        response.Position = 0;

        Assert.Null(await m_frames.ReadStateAsync(editor, CancellationToken.None));
        ScriptExecutionWorldState state = Assert.IsType<ScriptExecutionWorldState>(
            await m_frames.ReadStateAsync(editor, CancellationToken.None)
        );
        Assert.Equal(7, state.frameCount);
        Assert.Equal(-3, state.randomSeed);
        Assert.True(state.isPaused);
        Assert.Equal(active, state.activeSceneID);
        Assert.Equal([first, active], state.sceneIDs);

        request.Position = 0;
        Assert.Equal(
            (ScriptExecutionWorldCommand.ReadState, 0f, default(ReadOnlyMemory<byte>), (0, 0)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
    }

    [Fact]
    public async Task RejectsInvalidWorldStateOnReceive()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await m_frames.ReplyToStateAsync(worker, new ScriptExecutionWorldState(0, 0, false, null, []), CancellationToken.None);
        byte[] bytes = response.ToArray();
        const int FRAME_COUNT_OFFSET = sizeof(int) + 1;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(FRAME_COUNT_OFFSET), -1);
        response.Position = 0;
        await response.WriteAsync(bytes);
        response.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.ReadStateAsync(editor, CancellationToken.None).AsTask()
        );
    }

    [Fact]
    public async Task RoundTripsOneBoundedInputAndAcknowledgesCompletion()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await m_frames.AcknowledgeAsync(worker, changed: false, CancellationToken.None);
        response.Position = 0;
        var input = new byte[ScriptExecutionFrame.INPUT_BYTES_LIMIT];
        input[0] = 42;
        input[^1] = 13;
        await m_frames.AdvanceAsync(editor, 0.125f, input, CancellationToken.None);
        request.Position = 0;

        (
            ScriptExecutionWorldCommand command,
            float deltaTime,
            ReadOnlyMemory<byte> input,
            (int, int) size
        )? frame = await m_frames.ReceiveAsync(worker, CancellationToken.None);
        Assert.NotNull(frame);
        Assert.Equal(ScriptExecutionWorldCommand.Advance, frame.Value.command);
        Assert.Equal(0.125f, frame.Value.deltaTime);
        Assert.Equal(input, frame.Value.input.ToArray());
        Assert.Null(await m_frames.ReceiveAsync(worker, CancellationToken.None));
    }

    [Fact]
    public async Task CheckpointCarriesSceneIdentitiesFromTheSameFrameAndRejectsMismatchedState()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        Guid active = Guid.NewGuid();
        var state = new ScriptExecutionWorldState(82, 43, false, active, [Guid.NewGuid(), active]);
        var scenes = new ScriptExecutionSceneSet(active, [new byte[] { 1 }, new byte[] { 2 }]) { capturedState = state };
        await m_frames.ReplyToCaptureAsync(worker, scenes, null, CancellationToken.None);
        ScriptExecutionSceneSet mismatch = scenes with { capturedState = state with { sceneIDs = [active] } };
        await m_frames.ReplyToCaptureAsync(worker, mismatch, null, CancellationToken.None);
        response.Position = 0;
        ScriptExecutionSceneSet? captured = await m_frames.CaptureAsync(editor, null, CancellationToken.None);
        Assert.NotNull(captured?.capturedState);
        Assert.Equal(82, captured.capturedState.frameCount);
        Assert.Equal(state.sceneIDs, captured.capturedState.sceneIDs);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.CaptureAsync(editor, null, CancellationToken.None).AsTask()
        );
    }

    [Fact]
    public async Task DeclinedCaptureLeavesTheChannelReadyForTheNextFrame()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await m_frames.ReplyToCaptureAsync(worker, null, null, CancellationToken.None);
        await m_frames.AcknowledgeAsync(worker, changed: false, CancellationToken.None);
        response.Position = 0;
        Assert.Null(await m_frames.CaptureAsync(editor, null, CancellationToken.None));
        await m_frames.AdvanceAsync(editor, 0.125f, default, CancellationToken.None);
        request.Position = 0;

        Assert.Equal(
            (ScriptExecutionWorldCommand.Capture, 0f, default(ReadOnlyMemory<byte>), (0, 0)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
        Assert.Equal(
            (ScriptExecutionWorldCommand.Advance, 0.125f, default(ReadOnlyMemory<byte>), (0, 0)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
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
        await m_frames.RestorePreparationAsync(editor, scenes, null, CancellationToken.None);
        request.Position = 0;

        Assert.Equal(
            (ScriptExecutionWorldCommand.RestorePreparation, 0f, default(ReadOnlyMemory<byte>), (0, 0)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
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
            () => m_frames.AdvanceAsync(channel, deltaTime, default, CancellationToken.None)
        );
        Assert.Equal(0, request.Length);

        var payload = new byte[1 + sizeof(float) + 2 * sizeof(int)];
        payload[0] = 5;
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(1), deltaTime);
        await channel.WriteAsync(payload);
        request.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.ReceiveAsync(channel, CancellationToken.None).AsTask()
        );
    }

    [Fact]
    public async Task RejectsOversizedInputOnBothSides()
    {
        using var request = new MemoryStream();
        var channel = new ScriptExecutionChannel(request, request);
        var input = new byte[ScriptExecutionFrame.INPUT_BYTES_LIMIT + 1];
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => m_frames.AdvanceAsync(channel, 0.125f, input, CancellationToken.None)
        );
        Assert.Equal(0, request.Length);

        var payload = new byte[1 + sizeof(float) + 2 * sizeof(int) + input.Length];
        payload[0] = 5;
        await channel.WriteAsync(payload);
        request.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.ReceiveAsync(channel, CancellationToken.None).AsTask()
        );
        Assert.Equal(sizeof(int), request.Position);
    }
}

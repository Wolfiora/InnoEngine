using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Execution.Contracts.Tests;

public sealed class ScriptExecutionSceneSetTests
{
    [Fact]
    public async Task AudioOnlyPreparationCannotCarryAGameplayScene()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var invalid = new ScriptExecutionSceneSet(Guid.NewGuid(), [new byte[] { 1 }]) { audioOnly = true };
        await Assert.ThrowsAsync<InvalidDataException>(() => invalid.RestoreAsync(editor, CancellationToken.None));
        await ScriptExecutionSceneSet.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        var audition = new ScriptExecutionSceneSet(null, []) { audioOnly = true };
        await audition.RestoreAsync(editor, CancellationToken.None);
        request.Position = 0;
        ScriptExecutionSceneSet? received = await ScriptExecutionSceneSet.ReceiveAsync(worker, null, CancellationToken.None);
        Assert.NotNull(received);
        Assert.True(received.audioOnly);
        Assert.Empty(received.scenes);
    }

    [Fact]
    public async Task PreservesSceneOrderAndActiveIdentityAcrossFrameBoundaries()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var large = new byte[4 * 1024 * 1024 + 1];
        large[0] = 1;
        large[^1] = 2;
        byte[] small = [3, 4];
        var sceneSet = new ScriptExecutionSceneSet(Guid.NewGuid(), [large, small])
        {
            simulationState = new byte[] { 5, 6 },
            animationState = new byte[] { 7, 8 },
            inputState = new byte[] { 9 },
            viewports = new ScriptExecutionViewports((1280, 720), (800, 600))
        };
        await ScriptExecutionSceneSet.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        await sceneSet.RestoreAsync(editor, CancellationToken.None);
        request.Position = 0;

        ScriptExecutionSceneSet? received = await ScriptExecutionSceneSet.ReceiveAsync(worker, null, CancellationToken.None);

        Assert.NotNull(received);
        Assert.Equal(sceneSet.activeSceneID, received.activeSceneID);
        Assert.Equal(sceneSet.viewports, received.viewports);
        Assert.Null(received.randomSeed);
        Assert.Equal(sceneSet.animationState.ToArray(), received.animationState.ToArray());
        Assert.Equal(sceneSet.inputState.ToArray(), received.inputState.ToArray());
        Assert.Equal(sceneSet.simulationState.ToArray(), received.simulationState.ToArray());
        Assert.Collection(
            received.scenes,
            scene => Assert.Equal(large, scene.ToArray()),
            scene => Assert.Equal(small, scene.ToArray())
        );
    }

    [Fact]
    public async Task HandoffOnlyTransfersChangedBlocksAgainstTheAcknowledgedRevision()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var sender = new ScriptExecutionSceneJournal();
        var receiver = new ScriptExecutionSceneJournal();
        var original = new byte[1024 * 1024 + 1];
        new Random(137).NextBytes(original);
        byte[] changed = (byte[])original.Clone();
        changed[1]++;
        changed[^1]++;
        var first = new ScriptExecutionSceneSet(Guid.NewGuid(), [original, original]);
        var second = new ScriptExecutionSceneSet(Guid.NewGuid(), [changed, original, new byte[] { 3 }])
        {
            simulationState = new byte[] { 4 }
        };
        await ScriptExecutionSceneSet.AcknowledgeAsync(worker, CancellationToken.None);
        await ScriptExecutionSceneSet.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        await first.RestoreAsync(editor, sender, CancellationToken.None);
        using var declined = new MemoryStream();
        var unavailable = new ScriptExecutionChannel(Stream.Null, declined);
        await Assert.ThrowsAsync<InvalidDataException>(() => second.RestoreAsync(unavailable, sender, CancellationToken.None));
        long boundary = request.Position;
        await second.RestoreAsync(editor, sender, CancellationToken.None);
        Assert.InRange(request.Position - boundary, 4097, 5000);
        request.Position = 0;
        ScriptExecutionSceneSet? initial = await ScriptExecutionSceneSet.ReceiveAsync(worker, receiver, CancellationToken.None);
        ScriptExecutionSceneSet? final = await ScriptExecutionSceneSet.ReceiveAsync(worker, receiver, CancellationToken.None);
        Assert.NotNull(initial);
        Assert.NotNull(final);
        Assert.Equal(second.activeSceneID, final.activeSceneID);
        Assert.Equal(4, Assert.Single(final.simulationState.ToArray()));
        Assert.Equal(changed, final.scenes[0].ToArray());
        Assert.Equal(original, initial.scenes[0].ToArray());
        Assert.Equal(initial.scenes[1], final.scenes[1]);
        Assert.Equal(3, Assert.Single(final.scenes[2].ToArray()));
        Assert.Equal(request.Length, request.Position);
        request.Position = boundary;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => ScriptExecutionSceneSet.ReceiveAsync(worker, receiver, CancellationToken.None).AsTask()
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(int.MinValue)]
    public async Task EncodesAnExplicitSeedForAFreshWorld(int seed)
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var sceneSet = new ScriptExecutionSceneSet(null, []) { randomSeed = seed };
        await ScriptExecutionSceneSet.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        await sceneSet.RestoreAsync(editor, CancellationToken.None);
        request.Position = 0;

        ScriptExecutionSceneSet? received = await ScriptExecutionSceneSet.ReceiveAsync(worker, null, CancellationToken.None);

        Assert.NotNull(received);
        Assert.Equal(seed, received.randomSeed);
        Assert.Equal(default, received.viewports);
        Assert.True(received.simulationState.IsEmpty);
    }

    [Fact]
    public async Task RejectsAnExplicitSeedWithLiveSimulationState()
    {
        using var request = new MemoryStream();
        var channel = new ScriptExecutionChannel(request, request);
        var sceneSet = new ScriptExecutionSceneSet(null, []) { randomSeed = 0, simulationState = new byte[] { 1 } };

        await Assert.ThrowsAsync<InvalidDataException>(() => sceneSet.RestoreAsync(channel, CancellationToken.None));
        Assert.Equal(0, request.Length);
    }

    [Fact]
    public async Task RejectsOversizedPlaybackBeforeWritingTheCheckpoint()
    {
        using var request = new MemoryStream();
        var channel = new ScriptExecutionChannel(request, request);
        var scenes = new ScriptExecutionSceneSet(null, [])
        {
            simulationState = new byte[] { 1 },
            animationState = new byte[ScriptExecutionSceneSet.ANIMATION_BYTES_LIMIT + 1]
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => scenes.RestoreAsync(channel, CancellationToken.None));
        Assert.Equal(0, request.Length);
    }

    [Fact]
    public async Task RejectsOversizedAggregateBeforeReadingAnySceneBytes()
    {
        using var request = new MemoryStream();
        var channel = new ScriptExecutionChannel(request, request);
        const int HEADER_SIZE = 78;
        var header = new byte[HEADER_SIZE + 2 * sizeof(int)];
        header[0] = 3;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(17), 2);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(HEADER_SIZE), 64 * 1024 * 1024);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(HEADER_SIZE + sizeof(int)), 1);
        await channel.WriteAsync(header);
        request.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ScriptExecutionSceneSet.ReceiveAsync(channel, null, CancellationToken.None).AsTask()
        );
    }
}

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
        var sceneSet = new ScriptExecutionSceneSet(Guid.NewGuid(), [large, small]) { simulationState = new byte[] { 5, 6 } };
        await ScriptExecutionSceneSet.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        await sceneSet.RestoreAsync(editor, CancellationToken.None);
        request.Position = 0;

        ScriptExecutionSceneSet? received = await ScriptExecutionSceneSet.ReceiveAsync(worker, CancellationToken.None);

        Assert.NotNull(received);
        Assert.Equal(sceneSet.activeSceneID, received.activeSceneID);
        Assert.Equal(sceneSet.simulationState.ToArray(), received.simulationState.ToArray());
        Assert.Collection(
            received.scenes,
            scene => Assert.Equal(large, scene.ToArray()),
            scene => Assert.Equal(small, scene.ToArray())
        );
    }

    [Fact]
    public async Task RejectsOversizedAggregateBeforeReadingAnySceneBytes()
    {
        using var request = new MemoryStream();
        var channel = new ScriptExecutionChannel(request, request);
        var header = new byte[25 + 2 * sizeof(int)];
        header[0] = 3;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(17), 2);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(25), 64 * 1024 * 1024);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(29), 1);
        await channel.WriteAsync(header);
        request.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ScriptExecutionSceneSet.ReceiveAsync(channel, CancellationToken.None).AsTask()
        );
    }
}

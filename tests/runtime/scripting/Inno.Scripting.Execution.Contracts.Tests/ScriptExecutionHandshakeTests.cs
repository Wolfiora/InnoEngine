using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Execution.Contracts.Tests;

public sealed class ScriptExecutionHandshakeTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task BothPeersAuthenticateTheExactProductAndProjectGeneration(
        bool matchingSecret,
        bool matchingBuild
    ) {
        string name = Guid.NewGuid().ToString("N");
        const PipeOptions OPTIONS = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, OPTIONS);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, OPTIONS);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Task.WhenAll(server.WaitForConnectionAsync(timeout.Token), client.ConnectAsync(timeout.Token));

        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 16);
        byte[] hostSecret = RandomNumberGenerator.GetBytes(32);
        byte[] workerSecret = matchingSecret ? hostSecret : RandomNumberGenerator.GetBytes(32);
        Guid workerBuild = matchingBuild ? identity.productBuildID : Guid.NewGuid();
        Task initiate = new ScriptExecutionHandshake().InitiateAsync(
            new ScriptExecutionChannel(server, server),
            identity,
            hostSecret,
            timeout.Token
        ).AsTask();
        Task<ScriptExecutionIdentity> accept = new ScriptExecutionHandshake().AcceptAsync(
            new ScriptExecutionChannel(client, client),
            workerBuild,
            workerSecret,
            timeout.Token
        ).AsTask();

        if (matchingSecret && matchingBuild)
        {
            Assert.Equal(identity, await accept);
            await initiate;
            return;
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => accept);
        client.Dispose();
        await Assert.ThrowsAsync<InvalidDataException>(() => initiate);
    }
}

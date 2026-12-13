using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Inno.Editor.ProjectTests;

internal sealed class ProjectTestChannel(
    Guid generation,
    Func<byte[], Task<byte[]>> exchange
) : IDisposable
{
    private readonly int m_owner = Environment.CurrentManagedThreadId;
    private bool m_closed;

    /// <inheritdoc/>
    public void Dispose() => m_closed = true;

    internal ProjectTestReply Send(ProjectTestOperation operation)
    {
        ObjectDisposedException.ThrowIf(m_closed, this);
        if (Environment.CurrentManagedThreadId != m_owner)
        {
            throw new InvalidOperationException("Project tests require the test owner thread.");
        }
        var message = new ProjectTestMessage(generation, operation: operation);
        byte[] bytes = exchange(JsonSerializer.SerializeToUtf8Bytes(message)).GetAwaiter().GetResult();
        ProjectTestReply? reply = JsonSerializer.Deserialize<ProjectTestReply>(bytes);
        if (reply is null || reply.generation != generation)
        {
            throw new InvalidDataException("Stale test response.");
        }
        if (reply.failure is { } failure)
        {
            throw new InvalidOperationException(failure);
        }
        return reply;
    }
}

using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.ProjectTests;

internal sealed class ProjectTestSession(
    ScriptRoleClient client,
    Guid generation,
    CancellationToken cancellationToken
) : IDisposable
{
    private IDisposable? m_lease;

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            client.Dispose();
        }
        finally
        {
            m_lease?.Dispose();
        }
    }

    internal ProjectTestDescriptor[] Discover(ScriptCompilationResult compilation)
    {
        m_lease = compilation.AcquireLease();
        ProjectTestMessage message = Request(new ScriptTestDeployment(generation, compilation).Encode());
        return message.tests ?? throw new InvalidDataException("Missing project test descriptors.");
    }

    internal EditorTestResult Run(
        ProjectTestInvocation invocation,
        ProjectTestOwner owner
    ) {
        ProjectTestMessage message = Request(JsonSerializer.SerializeToUtf8Bytes(invocation));
        while (message.operation is { } operation)
        {
            ProjectTestReply reply = owner.Apply(operation);
            message = Request(JsonSerializer.SerializeToUtf8Bytes(reply));
        }
        return message.result is { } result && result.id == invocation.id
               ? result
               : throw new InvalidDataException("Unexpected project test result.");
    }

    private ProjectTestMessage Request(byte[] payload)
    {
        // Each authenticated process serves exactly one deployment.
        byte[] bytes = client.RequestAsync(1, payload, cancellationToken).GetAwaiter().GetResult();
        ProjectTestMessage? message = JsonSerializer.Deserialize<ProjectTestMessage>(bytes);
        if (message is null || message.generation != generation)
        {
            throw new InvalidDataException("Stale project test response.");
        }
        return message;
    }
}

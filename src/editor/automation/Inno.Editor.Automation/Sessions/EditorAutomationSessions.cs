using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;

namespace Inno.Editor.Automation;

/// <summary>
/// Publishes and reads current-user discovery records; connecting to the endpoint establishes actual liveness.
/// </summary>
public sealed class EditorAutomationSessions
{
    /// <summary>
    /// Gets the current user's dedicated Editor discovery directory.
    /// </summary>
    public string defaultDirectory
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InnoEngine",
            "Editor",
            "Sessions"
        );

    /// <summary>
    /// Reads neutral endpoint records without touching projects or executing Editor operations.
    /// </summary>
    /// <param name="directory">
    /// Explicit discovery directory, normally defaultDirectory; it is not created by this query.
    /// </param>
    /// <returns>
    /// Valid record snapshots in session-identity order. Unreadable, damaged and stale-format records are omitted.
    /// Callers must handshake before displaying a session as connectable.
    /// </returns>
    public IReadOnlyList<EditorAutomationSession> Discover(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            return [];
        }
        List<EditorAutomationSession> sessions = [];
        foreach (string path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                if (new FileInfo(path).Length is <= 0 or > 65_536)
                {
                    continue;
                }
                EditorAutomationSession? session = JsonSerializer.Deserialize(
                    File.ReadAllBytes(path),
                    EditorAutomationJsonContext.Default.EditorAutomationSession
                );
                if (session is not null
                    && session.protocolVersion == EditorAutomationProtocol.PROTOCOL_VERSION
                    && session.sessionID != Guid.Empty
                    && session.pipeName == PipeName(session.sessionID) && Path.IsPathFullyQualified(session.projectDirectory)
                    && Path.GetFileNameWithoutExtension(path) == session.sessionID.ToString("N")
                ) {
                    sessions.Add(session);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                // A partial external record or a retired endpoint is not an available session.
            }
        }
        return Array.AsReadOnly(sessions.OrderBy(static session => session.sessionID).ToArray());
    }

    /// <summary>
    /// Connects to the selected current-user endpoint and verifies the exact live session before returning ownership.
    /// </summary>
    /// <param name="session">
    /// Explicit discovery record. Its project, process and startup identity must also match the live endpoint.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels connection or handshake and releases the partially opened transport.
    /// </param>
    /// <returns>
    /// An owned connected client. The caller must dispose it when finished or disconnected.
    /// </returns>
    public async Task<EditorAutomationClient> ConnectAsync(
        EditorAutomationSession session,
        CancellationToken cancellationToken = default
    ) {
        var (client, _) = await ConnectWithHandshakeAsync(session, cancellationToken).ConfigureAwait(false);
        return client;
    }

    internal string Publish(
        string directory,
        EditorAutomationSession session
    ) {
        var userDirectory = new CurrentUserDirectory();
        var atomicFile = new AtomicFile();
        string root = userDirectory.Ensure(directory);
        string path = Path.Combine(root, session.sessionID.ToString("N") + ".json");
        atomicFile.WriteAllBytes(
            path,
            JsonSerializer.SerializeToUtf8Bytes(session, EditorAutomationJsonContext.Default.EditorAutomationSession),
            overwrite: false
        );
        return path;
    }

    internal string PipeName(Guid sessionID) => "inno-" + sessionID.ToString("N");

    internal async Task<(EditorAutomationClient client, EditorAutomationResponse handshake)> ConnectWithHandshakeAsync(
        EditorAutomationSession session,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(session);
        if (session.sessionID == Guid.Empty || session.protocolVersion != EditorAutomationProtocol.PROTOCOL_VERSION
            || session.pipeName != PipeName(session.sessionID)
        ) {
            throw new ArgumentException("The discovery record does not identify a current Editor endpoint.", nameof(session));
        }
        var pipe = new NamedPipeClientStream(
            ".",
            session.pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
        );
        var client = new EditorAutomationClient(session, pipe);
        try
        {
            await pipe.ConnectAsync(2000, cancellationToken).ConfigureAwait(false);
            EditorAutomationResponse response = await client.SendAsync(new EditorAutomationRequest
            {
                sessionID = session.sessionID,
                requestID = Guid.NewGuid(),
                operation = "hello"
            }, cancellationToken).ConfigureAwait(false);
            if (response.status != "Succeeded")
            {
                throw new IOException("The Editor rejected this session handshake: " + response.message);
            }
            if (response.data is not { } identity || !JsonElement.DeepEquals(identity, new EditorAutomationProtocol().Capture(session)))
            {
                throw new InvalidDataException("The live Editor identity differs from its project discovery record.");
            }
            return (client, response);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}

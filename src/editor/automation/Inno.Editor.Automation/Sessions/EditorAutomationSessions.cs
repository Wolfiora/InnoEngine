using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    public static string defaultDirectory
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
                    && session.processID > 0 && session.startedAt != default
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

    internal bool RetireIfExited(
        string directory,
        EditorAutomationSession session
    ) {
        try
        {
            using Process process = Process.GetProcessById(session.processID);
            // The endpoint was published after startup. A newer process with this PID cannot own it.
            if (!process.HasExited && process.StartTime.ToUniversalTime() <= session.startedAt.UtcDateTime)
            {
                return false;
            }
        }
        catch (ArgumentException)
        {
            // No process currently has this PID.
        }
        catch (Exception failure) when (failure is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            // Inaccessible process metadata is inconclusive. Still try the authenticated pipe.
            return false;
        }

        string path = Path.Combine(directory, session.sessionID.ToString("N") + ".json");
        try
        {
            byte[] expected = JsonSerializer.SerializeToUtf8Bytes(session, EditorAutomationJsonContext.Default.EditorAutomationSession);
            var file = new FileInfo(path);
            if (file.LinkTarget is null && file.Length == expected.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
            {
                file.Delete();
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Another client may have retired this record. Cleanup must not affect other endpoints.
        }
        return true;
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

    internal static string PipeName(Guid sessionID) => "inno-" + sessionID.ToString("N");
}

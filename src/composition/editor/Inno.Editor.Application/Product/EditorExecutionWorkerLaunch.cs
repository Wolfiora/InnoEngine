using System;
using System.Diagnostics;

namespace Inno.Editor.Application;

/// <summary>
/// Identifies the Editor build and private launch entry used by a project's execution process.
/// </summary>
/// <param name="productBuildID">
/// The build identity used by both ends of the private connection.
/// </param>
/// <param name="createStartInfo">
/// Creates fresh launch options for the opened project. The supervisor appends the worker role.
/// </param>
/// <param name="receivePresentation">
/// Consumes platform presentation metadata from the authenticated worker. The process is borrowed during the callback.
/// </param>
/// <param name="retirePresentation">
/// Releases pending platform presentation for a generation after its process exits.
/// </param>
/// <param name="startsAhead">
/// Whether opening a project starts its execution process before scripts are ready.
/// </param>
public sealed record EditorExecutionWorkerLaunch(
    Guid productBuildID,
    Func<string, ProcessStartInfo> createStartInfo,
    Action<Guid, long, Process, ReadOnlyMemory<byte>>? receivePresentation = null,
    Action<Guid, long>? retirePresentation = null,
    bool startsAhead = false
);

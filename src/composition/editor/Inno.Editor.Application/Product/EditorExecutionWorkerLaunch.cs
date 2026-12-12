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
public sealed record EditorExecutionWorkerLaunch(
    Guid productBuildID,
    Func<string, ProcessStartInfo> createStartInfo
);

using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Scripting;

[EditorQuery("scripting/status", description = "Reads current compilation progress, last build and latest explicit request outcome.")]
internal sealed class ScriptStatusQuery(EditorScripting scripting) : EditorQuery<ScriptStatus>
{
    /// <inheritdoc/>
    protected override ScriptStatus Capture(EditorQueryContext context)
    {
        IScriptCompilationTicket? ticket = scripting.currentTicket;
        ScriptCompilationResult? build = scripting.lastCompilation;
        return new ScriptStatus(
            scripting.state.ToString(),
            scripting.progress,
            scripting.authoringProcessID,
            ticket is null
            ? null
            : new ScriptRequest(ticket.requestID, ticket.state.ToString(), ticket.status, ticket.isCompleted, ticket.result?.buildID),
            build?.buildID,
            build?.success,
            build?.diagnostics.Count ?? 0,
            build?.compiledAssemblyNames ?? [],
            build?.reusedAssemblyNames ?? []
        );
    }
}

internal sealed record ScriptStatus(
    string state,
    EditorScriptCompilationProgress progress,
    int? authoringProcessID,
    ScriptRequest? latestRequest,
    Guid? buildID,
    bool? lastBuildSucceeded,
    int diagnosticCount,
    IReadOnlyList<string> compiled,
    IReadOnlyList<string> reused
);

internal sealed record ScriptRequest(
    long requestID,
    string state,
    string status,
    bool isCompleted,
    Guid? buildID
);

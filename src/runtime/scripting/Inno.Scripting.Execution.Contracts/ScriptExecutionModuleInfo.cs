using System.Collections.Immutable;

namespace Inno.Scripting.Execution;

/// <summary>
/// Detached description of one module or host object without live type or instance references.
/// </summary>
/// <param name="id">
/// Stable module or host object identifier.
/// </param>
/// <param name="name">
/// Display name.
/// </param>
/// <param name="typeName">
/// Qualified implementation name.
/// </param>
/// <param name="assembly">
/// Defining assembly name.
/// </param>
/// <param name="source">
/// Registration origin.
/// </param>
/// <param name="status">
/// Lifecycle state at capture.
/// </param>
/// <param name="lifetime">
/// Owning scope.
/// </param>
/// <param name="position">
/// One-based execution order, or zero outside the active schedule.
/// </param>
/// <param name="dependencies">
/// Direct prerequisites by ID.
/// </param>
/// <param name="isModule">
/// False for host services and backends.
/// </param>
public sealed record ScriptExecutionModuleInfo(
    string id,
    string name,
    string typeName,
    string assembly,
    string source,
    string status,
    string lifetime,
    int position,
    ImmutableArray<string> dependencies,
    bool isModule
);

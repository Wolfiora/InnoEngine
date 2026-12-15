namespace Inno.Storage.Runtime;

/// <summary>
/// Limits concurrent operations and the size of individual writes.
/// </summary>
/// <param name="maxPendingOperations">
/// Positive operation capacity.
/// </param>
/// <param name="maxWriteBytes">
/// Positive per-write byte budget.
/// </param>
public sealed record StorageRuntimeOptions(
    int maxPendingOperations = 128,
    int maxWriteBytes = 64 * 1024 * 1024
);

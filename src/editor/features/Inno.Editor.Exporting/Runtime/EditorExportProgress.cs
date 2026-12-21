namespace Inno.Editor.Exporting;

/// <summary>
/// Contains one owner-thread export presentation snapshot.
/// </summary>
/// <param name="operationID">
/// The export identity within this service.
/// </param>
/// <param name="fraction">
/// The last measured completion fraction, or null while the active phase has no measured total.
/// </param>
/// <param name="status">
/// The actual stage or outcome message.
/// </param>
/// <param name="error">
/// The current failure diagnostic, or empty.
/// </param>
/// <param name="isBusy">
/// Whether work still owns resources.
/// </param>
/// <param name="cancellationRequested">
/// Whether cancellation is draining work.
/// </param>
public readonly record struct EditorExportProgress(
    long operationID,
    float? fraction,
    string status,
    string error,
    bool isBusy,
    bool cancellationRequested
) {
    /// <summary>
    /// Gets Idle, Running, Canceling, Canceled, Failed or Succeeded for this operation.
    /// </summary>
    public string state { get; init; } = "Idle";

    /// <summary>
    /// Gets the installed destination on success.
    /// </summary>
    public string? outputPath { get; init; }

    /// <summary>
    /// Gets the packaged source or asset count on success.
    /// </summary>
    public int assetCount { get; init; }

    /// <summary>
    /// Gets the machine-readable diagnostics of the completed build.
    /// </summary>
    public Inno.Build.BuildDiagnostic[] diagnostics { get; init; } = [];
}

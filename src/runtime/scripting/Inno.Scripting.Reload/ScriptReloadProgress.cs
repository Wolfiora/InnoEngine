namespace Inno.Scripting.Reload;

/// <summary>
/// Atomically published progress owned by one reload request, containing no runtime or extension objects.
/// </summary>
/// <param name="operationID">
/// The host-local reload request sequence; zero precedes the first request.
/// </param>
/// <param name="fraction">
/// The fraction through compilation and activation.
/// </param>
/// <param name="stage">
/// The actual stage or terminal diagnostic.
/// </param>
/// <param name="cancellationRequested">
/// Whether cancellation has been requested and still requires owned work to drain.
/// </param>
/// <param name="canCancel">
/// Whether this exact operation currently admits cancellation.
/// </param>
/// <param name="isApplying">
/// Whether the host is preparing or publishing a replacement generation.
/// </param>
public sealed record ScriptReloadProgress(
    long operationID,
    float fraction,
    string stage,
    bool cancellationRequested,
    bool canCancel = false,
    bool isApplying = false
);

using System;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Editor.Scene;

/// <summary>
/// Connects project commands to the application's window and process lifetime.
/// </summary>
/// <param name="open">
/// Starts a separate editor and completes once it accepts the project, or null when unavailable.
/// </param>
/// <param name="close">
/// Requests orderly shutdown on the editor thread.
/// </param>
public sealed class EditorProjectLauncher(
    Func<string, CancellationToken, Task>? open,
    Action close
) {
    internal bool canOpen => open is not null;

    internal Task OpenAsync(
        string path,
        CancellationToken cancellationToken
    ) => open!(path, cancellationToken);

    internal void Close() => close();
}

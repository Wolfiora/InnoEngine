namespace Inno.Core.Jobs;

/// <summary>
/// Reports a completed tool invocation with both redirected streams.
/// </summary>
/// <param name="exitCode">
/// The operating system exit code.
/// </param>
/// <param name="output">
/// The complete standard output.
/// </param>
/// <param name="error">
/// The complete standard error.
/// </param>
public sealed record ProcessOutput(
    int exitCode,
    string output,
    string error
);

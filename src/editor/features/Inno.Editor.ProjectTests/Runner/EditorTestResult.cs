namespace Inno.Editor.ProjectTests;

/// <summary>
/// Describes the outcome of one project test.
/// </summary>
/// <param name="id">
/// The test identity.
/// </param>
/// <param name="passed">
/// Whether the test passed.
/// </param>
/// <param name="message">
/// The failure message, or an empty string.
/// </param>
/// <param name="stackTrace">
/// The failure stack trace, or an empty string.
/// </param>
/// <param name="frames">
/// The number of preview frames a Play test advanced.
/// </param>
/// <param name="milliseconds">
/// The elapsed wall-clock time.
/// </param>
public sealed record EditorTestResult(
    string id,
    bool passed,
    string message,
    string stackTrace,
    long frames,
    double milliseconds
);

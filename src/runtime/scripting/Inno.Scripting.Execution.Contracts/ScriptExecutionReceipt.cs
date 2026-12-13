namespace Inno.Scripting.Execution;

/// <summary>
/// Reports an acknowledged Play barrier without copying a rendered image.
/// </summary>
/// <param name="frame">
/// The last completed frame, including frames inherited across reload.
/// </param>
/// <param name="changed">
/// Whether the hierarchy changed since the previous receipt.
/// </param>
/// <param name="presentedSize">
/// The most recent ready surface dimensions, or null while hidden or unready.
/// </param>
/// <param name="textInput">
/// The current text control request, or null to release text input.
/// </param>
public readonly record struct ScriptExecutionReceipt(
    long frame,
    bool changed,
    (int width, int height)? presentedSize,
    ScriptExecutionTextInput? textInput
);

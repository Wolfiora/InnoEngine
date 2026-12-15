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
/// <param name="presentedViewports">
/// The most recent ready dimensions, independently for each viewport.
/// </param>
/// <param name="textInput">
/// The current text control request, or null to release text input.
/// </param>
/// <param name="presentationPending">
/// Whether a paused refresh still needs a presentation attempt, even if an older image is displayed.
/// </param>
public readonly record struct ScriptExecutionReceipt(
    long frame,
    bool changed,
    ScriptExecutionViewports presentedViewports,
    ScriptExecutionTextInput? textInput,
    bool presentationPending
);

using Inno.Core.Input;

namespace Inno.Input;

/// <summary>
/// Admits caller-owned text-entry requests into the current input session.
/// </summary>
public interface ITextInputService
{
    /// <summary>
    /// Requests platform text entry for one focused text control. The caller releases the returned
    /// session on control or plugin retirement. An unsupported host throws NotSupportedException;
    /// a second live request in the same input session throws InvalidOperationException.
    /// </summary>
    /// <param name="area">
    /// The caret rectangle relative to the input surface.
    /// </param>
    /// <returns>
    /// A caller-owned request. The host opens text input only while the surface owns focus.
    /// </returns>
    TextInputSession BeginTextInput(TextInputArea area);
}

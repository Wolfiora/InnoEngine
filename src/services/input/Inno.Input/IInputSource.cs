namespace Inno.Input;

/// <summary>
/// Opens an independent input connection for each session using this source.
/// </summary>
public interface IInputSource
{
    /// <summary>
    /// Creates an isolated input backend owned by one runtime session.
    /// </summary>
    /// <returns>
    /// A caller-owned input backend connected to this source.
    /// </returns>
    IInputBackend CreateBackend();
}

using System;

namespace Inno.Input.Runtime;

/// <summary>
/// Opens session input through a factory supplied by a worker or preview.
/// </summary>
/// <param name="createBackend">
/// Creates the input connection owned by the session.
/// </param>
public sealed class InputSource(Func<IInputBackend> createBackend) : IInputSource
{
    /// <inheritdoc/>
    public IInputBackend CreateBackend() => createBackend();
}

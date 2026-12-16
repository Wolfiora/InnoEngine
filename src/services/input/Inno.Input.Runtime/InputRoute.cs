using System;

namespace Inno.Input.Runtime;

/// <summary>
/// Binds a session to its product-selected event source, including remote preview input.
/// </summary>
/// <param name="open">
/// Opens a fresh connection. The input host releases it when the session disconnects.
/// </param>
public sealed record InputRoute(Func<IInputBackend> open);

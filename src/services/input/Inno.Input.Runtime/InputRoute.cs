using System;

namespace Inno.Input.Runtime;

/// <summary>
/// Binds a session to its product-selected event source, including remote preview input.
/// </summary>
/// <param name="open">
/// Opens a fresh connection. The session releases it on shutdown.
/// </param>
public sealed record InputRoute(Func<IInputBackend> open);

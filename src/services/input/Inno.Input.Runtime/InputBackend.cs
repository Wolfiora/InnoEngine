using System;

namespace Inno.Input.Runtime;

/// <summary>
/// Supplies the input connection factory selected for one session.
/// </summary>
/// <param name="createConnection">
/// Opens a connection during module startup. The input module disposes it when it stops.
/// </param>
public sealed record InputBackend(Func<IInputBackend> createConnection);

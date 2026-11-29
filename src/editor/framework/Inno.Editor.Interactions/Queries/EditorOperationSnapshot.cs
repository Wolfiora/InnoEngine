using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Captures one pending continuous edit without exposing its History transaction.
/// </summary>
/// <param name="operationID">
/// The identity returned by the owning client's begin request.
/// </param>
/// <param name="clientID">
/// The action client that owns the edit; only that client may update, commit or cancel it.
/// </param>
/// <param name="name">
/// The History name the edit commits under.
/// </param>
/// <param name="generation">
/// The extension catalog generation the edit began in; a newer active generation means it is retiring.
/// </param>
public sealed record EditorOperationSnapshot(
    Guid operationID,
    Guid clientID,
    string name,
    Guid generation
);

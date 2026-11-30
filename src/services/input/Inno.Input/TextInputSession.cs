using System;
using Inno.Core.Identity;
using Inno.Core.Input;

namespace Inno.Input;

/// <summary>
/// Owns one text-entry request in an input session. The host admits it only while its surface owns focus.
/// Dispose when the text control closes or its owning system/plugin retires. All calls belong to the
/// owning runtime execution thread; no native window or hardware thread is exposed to the caller.
/// </summary>
public abstract class TextInputSession : IdentityObject, IDisposable
{
    /// <summary>
    /// Updates the caret rectangle before the host's next presentation boundary.
    /// A retired request rejects updates; focus loss suspends admission without destroying the request.
    /// </summary>
    /// <param name="area">
    /// The caret rectangle in the same logical surface coordinates as input pointer positions.
    /// </param>
    public abstract void Update(TextInputArea area);

    /// <summary>
    /// Cancels this request without affecting a later request. Repeated disposal has no effect.
    /// </summary>
    public abstract void Dispose();
}

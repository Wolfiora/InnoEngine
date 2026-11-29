using System;
using Inno.Core.Input;

namespace Inno.Core.Events;

/// <summary>
/// A neutral platform gamepad transition. Connection tokens last only until disconnection;
/// the input session maps them to its own Core identity before exposing device snapshots.
/// </summary>
public sealed class GamepadEvent : Event
{
    /// <summary>
    /// Creates a copied connection or normalized control transition.
    /// </summary>
    /// <param name="connection">
    /// A nonempty token unique to this physical connection lifetime.
    /// </param>
    /// <param name="kind">
    /// Connection, value or disconnection.
    /// </param>
    /// <param name="control">
    /// The physical control for value changes.
    /// </param>
    /// <param name="value">
    /// Normalized control value, ignored for connection events.
    /// </param>
    public GamepadEvent(
        Guid connection,
        GamepadEventKind kind,
        GamepadControl control = default,
        double value = 0
    ) {
        if (connection == Guid.Empty)
        {
            throw new ArgumentException("A gamepad connection requires an identity.", nameof(connection));
        }
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(control)) throw new ArgumentOutOfRangeException(nameof(kind));
        double minimum = control <= GamepadControl.RightY ? -1 : 0;
        if (!double.IsFinite(value) || value < minimum || value > 1
            || control >= GamepadControl.South && value != 0 && value != 1
        ) {
            throw new ArgumentOutOfRangeException(nameof(value));
        }
        this.connection = connection;
        this.kind = kind;
        this.control = control;
        this.value = value;
    }

    /// <summary>
    /// Gets the physical connection token; this is not a persistent game identity.
    /// </summary>
    public Guid connection { get; }

    /// <summary>
    /// Gets the transition kind.
    /// </summary>
    public GamepadEventKind kind { get; }

    /// <summary>
    /// Gets the affected control for value changes.
    /// </summary>
    public GamepadControl control { get; }

    /// <summary>
    /// Gets the normalized value for value changes.
    /// </summary>
    public double value { get; }
}

/// <summary>
/// Identifies a platform gamepad connection or control transition.
/// </summary>
public enum GamepadEventKind
{
    /// <summary>
    /// A device became available.
    /// </summary>
    Connected,
    /// <summary>
    /// A control changed.
    /// </summary>
    ValueChanged,
    /// <summary>
    /// A connection ended. Reconnection requires a new token.
    /// </summary>
    Disconnected
}

using System;

namespace Inno.Adapter.Platform;

/// <summary>
/// Identifies an open native surface ABI understood by cooperating window and graphics adapters.
/// </summary>
public readonly record struct PlatformNativeHandleID
{
    /// <summary>
    /// Identifies the Win32 HWND surface ABI.
    /// </summary>
    public const string WIN32 = "inno.surface.win32";

    /// <summary>
    /// Identifies the Cocoa window surface ABI.
    /// </summary>
    public const string COCOA = "inno.surface.cocoa";

    /// <summary>
    /// Identifies the UTF-8 canvas selector surface ABI.
    /// </summary>
    public const string BROWSER_CANVAS = "inno.surface.browser-canvas";

    /// <summary>
    /// Creates an ordinal, case-sensitive ABI identifier.
    /// </summary>
    /// <param name="value">
    /// Stable nonempty identifier without whitespace.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The identifier is empty or contains whitespace.
    /// </exception>
    public PlatformNativeHandleID(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        foreach (char character in value)
        {
            if (char.IsWhiteSpace(character))
            {
                throw new ArgumentException("A native surface identifier cannot contain whitespace.", nameof(value));
            }
        }
        this.value = value;
    }

    /// <summary>
    /// Gets the stable identifier; the default value is unassigned.
    /// </summary>
    public string value { get; } = string.Empty;

    /// <summary>
    /// Gets whether a surface ABI was assigned.
    /// </summary>
    public bool isValid => !string.IsNullOrWhiteSpace(value);

    /// <summary>
    /// Returns the identifier without resolving an implementation.
    /// </summary>
    /// <returns>
    /// The stable identifier, or an empty string when unassigned.
    /// </returns>
    public override string ToString() => value ?? string.Empty;
}

using System;

namespace Inno.Editor.Core;

/// <summary>
/// Identifies an extensible syntax highlighting role independently of the theme.
/// </summary>
/// <remarks>
/// Language providers can declare their own immutable styles with a namespace-qualified key.
/// Presentations can look up that key, then walk its fallback chain, before using the default text appearance.
/// </remarks>
public sealed record EditorTextStyle
{
    /// <summary>
    /// Declares a syntax role and its optional fallback.
    /// </summary>
    /// <param name="key">
    /// The stable, case-sensitive palette key without a presentation-specific prefix.
    /// </param>
    /// <param name="fallback">
    /// The next style to try if the palette does not define the key.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The key is empty or whitespace.
    /// </exception>
    public EditorTextStyle(
        string key,
        EditorTextStyle? fallback = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        this.key = key;
        this.fallback = fallback;
    }

    /// <summary>
    /// Gets the stable, case-sensitive palette key.
    /// </summary>
    public string key { get; }

    /// <summary>
    /// Gets the next palette role to try, or null when the chain ends.
    /// </summary>
    public EditorTextStyle? fallback { get; }

    /// <summary>
    /// Resolves the first available palette role, starting with this style.
    /// </summary>
    /// <param name="isAvailable">
    /// Tests whether a presentation supplies the specified key.
    /// </param>
    /// <returns>
    /// The matching key, or null when the presentation should use its default appearance.
    /// </returns>
    public string? ResolveKey(Func<string, bool> isAvailable)
    {
        ArgumentNullException.ThrowIfNull(isAvailable);
        for (EditorTextStyle? style = this; style is not null; style = style.fallback)
        {
            if (isAvailable(style.key))
            {
                return style.key;
            }
        }
        return null;
    }
}

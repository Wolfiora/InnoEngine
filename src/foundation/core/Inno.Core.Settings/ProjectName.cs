using System;
using System.Text;

namespace Inno.Core.Settings;

/// <summary>
/// Converts authored names into portable project and project-local identifiers.
/// </summary>
public readonly struct ProjectName
{
    /// <summary>
    /// Creates a portable initial project identifier from a user-facing project name.
    /// </summary>
    /// <param name="name">
    /// The project name used to derive the initial namespace.
    /// </param>
    /// <returns>
    /// A portable initial project identifier.
    /// </returns>
    public ProjectID Project(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var builder = new StringBuilder(name.Length);
        bool pendingSeparator = false;
        foreach (char character in name.Trim())
        {
            if (character is >= 'A' and <= 'Z')
            {
                Append((char)(character + ('a' - 'A')));
            }
            else if (character is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                Append(character);
            }
            else
            {
                pendingSeparator = builder.Length > 0;
            }
        }
        string value = builder.Length == 0 ? "inno.project" : builder.ToString();
        return new ProjectID(string.Equals(value, "project", StringComparison.Ordinal) ? "inno.project" : value);

        void Append(char character)
        {
            if (pendingSeparator)
            {
                builder.Append('-');
            }
            pendingSeparator = false;
            builder.Append(character);
        }
    }

    /// <summary>
    /// Creates a deterministic portable local identity from a display name.
    /// </summary>
    /// <param name="name">
    /// The user-facing name.
    /// </param>
    /// <returns>
    /// The normalized local identity.
    /// </returns>
    public ProjectLocalID Local(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var builder = new StringBuilder(name.Length);
        bool pendingSeparator = false;
        foreach (char character in name.Trim())
        {
            if (character is >= 'A' and <= 'Z')
            {
                AppendSeparator(builder, ref pendingSeparator);
                builder.Append((char)(character + ('a' - 'A')));
            }
            else if (character is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                AppendSeparator(builder, ref pendingSeparator);
                builder.Append(character);
            }
            else if (character is ' ' or '\t' or '.' or '-' or '_')
            {
                pendingSeparator = builder.Length > 0;
            }
            else
            {
                throw new ArgumentException(
                    "A project-scoped name must use ASCII letters, digits, spaces, dots, hyphens, or underscores.",
                    nameof(name)
                );
            }
        }
        if (builder.Length == 0)
        {
            throw new ArgumentException("A project-scoped name must contain a letter or digit.", nameof(name));
        }
        return new ProjectLocalID(builder.ToString());
    }

    internal void ValidatePortable(
        string value,
        string label,
        string parameterName
    ) {
        if (value.Length > 128)
        {
            throw new ArgumentException($"{label} cannot exceed 128 characters.", parameterName);
        }
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            bool valid = character is >= 'a' and <= 'z'
                         || character is >= '0' and <= '9'
                         || character is '.' or '-' or '_';
            if (!valid)
            {
                throw new ArgumentException(
                    $"{label} must use lowercase ASCII letters, digits, dots, hyphens, or underscores.",
                    parameterName
                );
            }
        }
        if (value[0] is '.' or '-' or '_' || value[^1] is '.' or '-' or '_')
        {
            throw new ArgumentException($"{label} must begin and end with a letter or digit.", parameterName);
        }
        if (value.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"{label} cannot contain empty namespace segments.", parameterName);
        }
    }

    private void AppendSeparator(
        StringBuilder builder,
        ref bool pendingSeparator
    ) {
        if (pendingSeparator && builder.Length > 0)
        {
            builder.Append('-');
        }
        pendingSeparator = false;
    }
}

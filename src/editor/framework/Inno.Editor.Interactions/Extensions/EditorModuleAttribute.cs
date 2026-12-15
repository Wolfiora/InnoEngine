using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Registers an editor feature module with a stable identity for automatic discovery.
/// </summary>
/// <remarks>
/// The editor derives start, update and stop order from the modules that each start callback requests through
/// <see cref="IEditorModules"/>. Declared dependencies also apply.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EditorModuleAttribute : Attribute
{
    /// <summary>
    /// Creates a module registration with a stable identity.
    /// </summary>
    /// <param name="id">
    /// The globally unique module identifier used for discovery diagnostics and optional persisted
    /// module state.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="id"/> is empty.
    /// </exception>
    public EditorModuleAttribute(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("An editor module identifier is required.", nameof(id));
        }
        this.id = id;
    }

    /// <summary>
    /// Gets the stable module identifier.
    /// </summary>
    public string id { get; }

    /// <summary>
    /// Gets or sets the priority among ready modules, lowest first, then ordinal ID.
    /// </summary>
    public int order { get; set; }

    /// <summary>
    /// Gets or sets the IDs that must start before this module.
    /// </summary>
    public string[] dependencies { get; set; } = [];
}

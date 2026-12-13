using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// Carries one versioned command selected from the authoring query.
/// </summary>
public sealed class AuthoringInvocation : ISerializable
{
    /// <summary>
    /// Gets or sets the stable command identifier.
    /// </summary>
    [SerializableProperty]
    public string id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the worker generation that supplied the command.
    /// </summary>
    [SerializableProperty]
    public long generation { get; set; }

    /// <summary>
    /// Gets or sets the observed target revision.
    /// </summary>
    [SerializableProperty]
    public long revision { get; set; }

    /// <summary>
    /// Gets or sets the user input passed to the worker.
    /// </summary>
    [SerializableProperty]
    public string input { get; set; } = string.Empty;
}

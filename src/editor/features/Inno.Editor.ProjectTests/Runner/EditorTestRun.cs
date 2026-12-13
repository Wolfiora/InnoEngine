using System;
using Inno.Core.Serialization;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Selects the project tests run by <c>test/run</c>.
/// </summary>
public sealed class EditorTestRun : ISerializable
{
    /// <summary>
    /// Gets or sets a case-insensitive substring of the test identities to run. An empty filter runs every discovered test,
    /// but <c>test/run</c> fails when none match.
    /// </summary>
    [SerializableProperty]
    public string filter { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the generation from test/list. Empty selects the current catalog.
    /// </summary>
    [SerializableProperty]
    public Guid expectedGeneration { get; set; }
}

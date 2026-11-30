using Inno.Core.Serialization;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Selects the project tests run by <c>test/run</c>.
/// </summary>
public sealed class EditorTestRun : ISerializable
{
    /// <summary>
    /// Gets or sets a case-insensitive substring of the test identities to run; empty runs every test.
    /// </summary>
    [SerializableProperty]
    public string filter { get; set; } = string.Empty;
}

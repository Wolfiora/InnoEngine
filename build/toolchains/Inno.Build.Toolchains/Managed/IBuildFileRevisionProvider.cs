using Microsoft.Win32.SafeHandles;

namespace Inno.Build.Toolchains;

/// <summary>
/// Supplies filesystem revision evidence for a development build. Unsupported evidence requires normal preparation.
/// </summary>
public interface IBuildFileRevisionProvider
{
    /// <summary>
    /// Identifies the active journal for the selected volume.
    /// </summary>
    /// <param name="root">
    /// An absolute filesystem volume root.
    /// </param>
    /// <returns>
    /// A journal identity, or null when continuity cannot be established.
    /// </returns>
    string? GetJournal(string root);

    /// <summary>
    /// Reads a file identity and its most recent recorded change while writers are excluded.
    /// </summary>
    /// <param name="file">
    /// A borrowed open handle held by the caller for this read.
    /// </param>
    /// <returns>
    /// The identity and revision, or null if the file has no reliable change information.
    /// </returns>
    string? GetRevision(SafeFileHandle file);
}

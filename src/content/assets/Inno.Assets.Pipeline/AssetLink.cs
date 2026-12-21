using System;

namespace Inno.Assets.Pipeline;

/// <summary>
/// A direct catalog edge captured without loading either asset.
/// </summary>
/// <param name="source">
/// Asset declaring the dependency.
/// </param>
/// <param name="target">
/// Current path or the last known path for an unresolved reference.
/// </param>
/// <param name="targetID">
/// Persistent destination for runtime references, empty for source dependencies.
/// </param>
/// <param name="isImport">
/// Whether the source is consumed by the importer.
/// </param>
/// <param name="isMissing">
/// Whether the import source or referenced runtime identity is missing.
/// </param>
public sealed record AssetLink(
    string source,
    string target,
    Guid targetID,
    bool isImport,
    bool isMissing
);

using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Core.Diagnostics;

/// <summary>
/// Identifies the rejected contribution and its related types using copied values that survive generation retirement.
/// </summary>
/// <remarks>
/// Related types belong to the rejected contribution's module. Their presence does not mean an existing object is broken:
/// consumers correlate only objects already reported as Missing. This value owns no module, exception or callback.
/// </remarks>
public sealed class DiagnosticOrigin
{
    /// <summary>
    /// Copies the exact candidate identity and its affected type identities.
    /// </summary>
    /// <param name="ownerID">
    /// The module or other diagnostic owner's stable identity.
    /// </param>
    /// <param name="generation">
    /// The attempted owner generation, including candidates that never became active.
    /// </param>
    /// <param name="contributionID">
    /// The stable identity of the contribution that failed.
    /// </param>
    /// <param name="relatedTypeIDs">
    /// Types supplied by that same candidate module; copied and deduplicated.
    /// </param>
    /// <param name="providerID">
    /// The owning plugin identity, or null when not provided by a plugin.
    /// </param>
    /// <param name="inputID">
    /// The candidate content fingerprint, or null when unavailable.
    /// </param>
    /// <exception cref="ArgumentException">
    /// An owner or type identity is empty.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The related identities are null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The generation is negative.
    /// </exception>
    public DiagnosticOrigin(
        string ownerID,
        long generation,
        Guid contributionID,
        IEnumerable<Guid> relatedTypeIDs,
        string? providerID = null,
        string? inputID = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerID);
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        ArgumentNullException.ThrowIfNull(relatedTypeIDs);
        Guid[] identities = relatedTypeIDs.Distinct().OrderBy(static id => id).ToArray();
        if (contributionID == Guid.Empty || identities.Contains(Guid.Empty))
        {
            throw new ArgumentException("Diagnostic type identities cannot be empty.");
        }
        this.ownerID = ownerID;
        this.generation = generation;
        this.contributionID = contributionID;
        this.relatedTypeIDs = Array.AsReadOnly(identities);
        this.providerID = providerID;
        this.inputID = inputID;
    }

    /// <summary>
    /// Gets the stable owning module identity.
    /// </summary>
    public string ownerID { get; }

    /// <summary>
    /// Gets the attempted owner generation.
    /// </summary>
    public long generation { get; }

    /// <summary>
    /// Gets the exact contribution that failed.
    /// </summary>
    public Guid contributionID { get; }

    /// <summary>
    /// Gets the copied stable types supplied by that same candidate module.
    /// </summary>
    public IReadOnlyList<Guid> relatedTypeIDs { get; }

    /// <summary>
    /// Gets the plugin identity, or null for a non-plugin contribution.
    /// </summary>
    public string? providerID { get; }

    /// <summary>
    /// Gets the candidate content fingerprint, or null when unavailable.
    /// </summary>
    public string? inputID { get; }

    internal bool Matches(DiagnosticOrigin? other)
        => other is not null
           && ownerID == other.ownerID
           && generation == other.generation
           && contributionID == other.contributionID
           && providerID == other.providerID
           && inputID == other.inputID
           && relatedTypeIDs.SequenceEqual(other.relatedTypeIDs);
}

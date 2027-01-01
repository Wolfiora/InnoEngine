using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Inno.Build.Toolchains;

/// <summary>
/// Freezes the complete binding request before ownership waits or candidate creation.
/// </summary>
public sealed class NativeBindingGenerationRequest
{
    /// <summary>
    /// Captures explicit owners and a target without discovering components or parsing a build project.
    /// </summary>
    /// <param name="components">
    /// The component owners, each declaring one binding definition.
    /// </param>
    /// <param name="targetID">
    /// The target identity selecting a declared configuration.
    /// </param>
    /// <param name="checkOnly">
    /// Whether to compare complete output without publishing a candidate.
    /// </param>
    /// <param name="expectedFingerprints">
    /// Optional expected identities indexed by Native project; mismatches reject the request.
    /// </param>
    /// <param name="componentOptions">
    /// Explicit component configurations keyed by native owner project, or null for component defaults.
    /// </param>
    /// <param name="force">
    /// Requests a fresh maintenance candidate regardless of cached rendered output.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A target, owner or expected identity is invalid or duplicated.
    /// </exception>
    public NativeBindingGenerationRequest(
        IEnumerable<NativeComponentDescriptor> components,
        string targetID,
        bool checkOnly = false,
        IReadOnlyDictionary<string, string>? expectedFingerprints = null,
        IReadOnlyDictionary<string, NativeComponentBuildOptions>? componentOptions = null,
        bool force = false
    ) {
        ArgumentNullException.ThrowIfNull(components);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetID);
        if (targetID is "." or ".."
            || targetID.Any(static character => (
                !char.IsAsciiLetterOrDigit(character)
                && character is not ('-' or '_' or '.')
            ))
        ) {
            throw new ArgumentException("Binding requests require a portable target.");
        }
        NativeComponentDescriptor[] owners = components.ToArray();
        if (owners.Any(static owner => owner is null || owner.bindingDefinition is null)
            || owners.Select(static owner => owner.nativeProject).Distinct(StringComparer.Ordinal).Count() != owners.Length
        ) {
            throw new ArgumentException("Binding owners must be distinct and declare their sole definition.", nameof(components));
        }
        this.components = Array.AsReadOnly(owners);
        this.targetID = targetID;
        this.checkOnly = checkOnly;
        this.force = force;
        var expected = new Dictionary<string, string>(expectedFingerprints ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        if (expected.Any(pair => (
            !owners.Any(owner => owner.nativeProject == pair.Key)
            || string.IsNullOrWhiteSpace(pair.Value)
        ))) {
            throw new ArgumentException("An expected identity must belong to the requested binding closure.", nameof(expectedFingerprints));
        }
        this.expectedFingerprints = new ReadOnlyDictionary<string, string>(expected);
        this.componentOptions = new ReadOnlyDictionary<string, NativeComponentBuildOptions>(
            new Dictionary<string, NativeComponentBuildOptions>(
                componentOptions ?? new Dictionary<string, NativeComponentBuildOptions>(),
                StringComparer.Ordinal
            )
        );
    }

    /// <summary>
    /// Gets the immutable component closure owned by this request.
    /// </summary>
    public IReadOnlyList<NativeComponentDescriptor> components { get; }

    /// <summary>
    /// Gets the explicit configuration target, independent of the build execution host.
    /// </summary>
    public string targetID { get; }

    /// <summary>
    /// Gets whether publication is forbidden and current output must match fresh generation.
    /// </summary>
    public bool checkOnly { get; }

    /// <summary>
    /// Gets whether a fresh maintenance candidate is required.
    /// </summary>
    public bool force { get; }

    /// <summary>
    /// Gets the expected identities which must match before any candidate is generated.
    /// </summary>
    public IReadOnlyDictionary<string, string> expectedFingerprints { get; }

    /// <summary>
    /// Gets explicit component binding and linkage choices.
    /// </summary>
    public IReadOnlyDictionary<string, NativeComponentBuildOptions> componentOptions { get; }
}

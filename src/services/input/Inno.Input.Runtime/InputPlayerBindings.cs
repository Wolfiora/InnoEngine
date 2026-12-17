using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Input;
using Inno.Core.Serialization;
using Inno.Storage;

namespace Inno.Input.Runtime;

/// <summary>
/// Stores Player control assignments separately from a deployed Input Action Profile.
/// </summary>
/// <remarks>
/// Each document replaces the complete set of overrides for one persistent profile. Authored maps,
/// actions, processors and directions remain authoritative. A stale slot is reported and ignored.
/// </remarks>
public sealed partial class InputPlayerBindings
{
    private const int MAX_BYTES = 256 * 1024;

    private readonly Dictionary<(string action, string binding), Assignment> m_slots = [];

    private InputPlayerBindings(IReadOnlyList<Assignment> assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        foreach (Assignment assignment in assignments)
        {
            if (string.IsNullOrWhiteSpace(assignment.actionID) || string.IsNullOrWhiteSpace(assignment.bindingID)
                || !m_slots.TryAdd((assignment.actionID, assignment.bindingID), assignment)
            ) {
                throw new InvalidOperationException("Player input bindings must target unique, nonempty action and slot IDs.");
            }
        }
    }

    /// <summary>
    /// Atomically writes the complete override list to the application's storage sandbox.
    /// </summary>
    /// <param name="storage">
    /// The Player's application-specific storage.
    /// </param>
    /// <param name="serialization">
    /// The active Player serialization registry.
    /// </param>
    /// <param name="profile">
    /// The deployed persistent action profile.
    /// </param>
    /// <param name="assignments">
    /// Unique assignments to existing slots. Pass an empty collection to clear overrides.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the storage operation.
    /// </param>
    /// <returns>
    /// A task that completes when the replacement is committed.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// An assignment is malformed, duplicate, or refers to a missing slot.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The encoded assignments exceed the override limit.
    /// </exception>
    public static ValueTask SaveAsync(
        IApplicationStorage storage,
        SerializationRegistry serialization,
        InputActionProfile profile,
        IReadOnlyList<Assignment> assignments,
        CancellationToken cancellationToken = default
    ) {
        StorageKey key = KeyFor(profile);
        profile.Validate();
        var bindings = new InputPlayerBindings(assignments);
        bindings.Apply(profile, static message => throw new InvalidOperationException(message));
        byte[] bytes = serialization.Serialize(new Document { assignments = assignments.ToArray() });
        if (bytes.Length > MAX_BYTES)
        {
            throw new InvalidDataException("Player input bindings exceed the override size limit.");
        }
        return storage.WriteAsync(key, bytes, cancellationToken);
    }

    /// <summary>
    /// Loads the Player's persisted assignments into a detached profile for the next session frame.
    /// </summary>
    /// <param name="storage">
    /// The Player's application-specific storage.
    /// </param>
    /// <param name="serialization">
    /// The active Player serialization registry.
    /// </param>
    /// <param name="profile">
    /// The deployed persistent action profile.
    /// </param>
    /// <param name="reportStaleSlot">
    /// Receives a diagnostic for each override whose authored slot no longer exists.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the storage operation.
    /// </param>
    /// <returns>
    /// The merged profile, or the authored profile when there is no stored override.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The authored profile or a stored assignment is invalid.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The stored payload exceeds the override size limit.
    /// </exception>
    public static async ValueTask<InputActionProfile> LoadAsync(
        IApplicationStorage storage,
        SerializationRegistry serialization,
        InputActionProfile profile,
        Action<string> reportStaleSlot,
        CancellationToken cancellationToken = default
    ) {
        byte[]? bytes = await storage.ReadAsync(KeyFor(profile), cancellationToken).ConfigureAwait(false);
        if (bytes is null)
        {
            return profile;
        }
        if (bytes.Length > MAX_BYTES)
        {
            throw new InvalidDataException("Player input bindings exceed the override size limit.");
        }
        Document document = serialization.Deserialize<Document>(bytes);
        profile.Validate();
        return new InputPlayerBindings(document.assignments).Apply(profile, reportStaleSlot);
    }

    private InputActionProfile Apply(
        InputActionProfile profile,
        Action<string> onStaleSlot
    ) {
        var result = new InputActionProfile
        {
            maps = profile.maps.Select(map => new InputActionMap
            {
                id = map.id,
                priority = map.priority,
                enabledByDefault = map.enabledByDefault,
                actions = map.actions.Select(action => new InputActionDefinition
                {
                    id = action.id,
                    kind = action.kind,
                    bindings = action.bindings.Select(binding => Replace(action.id, binding)).ToArray()
                }).ToArray()
            }).ToArray()
        };
        result.Validate();
        foreach (var slot in m_slots.Keys)
        {
            onStaleSlot($"Stored input assignment '{slot.action}/{slot.binding}' has no authored binding slot.");
        }
        return result;

        InputActionBinding Replace(
            string actionID,
            InputActionBinding binding
        ) {
            if (m_slots.Remove((actionID, binding.id), out Assignment assignment))
            {
                binding.deviceID = assignment.deviceID;
                binding.controlID = assignment.controlID;
                binding.modifiers = assignment.modifiers;
            }
            return binding;
        }
    }

    private static StorageKey KeyFor(InputActionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Guid id = profile.identity.persistentID;
        if (id == Guid.Empty || profile.isMissing)
        {
            throw new InvalidOperationException("Player overrides require a deployed Input Action Profile with a persistent identity.");
        }
        return new StorageKey($"input/bindings/{id:N}.inno");
    }

    /// <summary>
    /// Declares a control replacement for a stable binding slot. Two empty IDs clear the slot.
    /// </summary>
    public struct Assignment : ISerializable
    {
        /// <summary>
        /// Creates an unassigned replacement. Supply a stable action and slot ID before saving.
        /// </summary>
        public Assignment() {}

        /// <summary>
        /// Gets or sets the profile-wide stable action ID.
        /// </summary>
        [SerializableProperty]
        public string actionID { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the stable slot ID within the action.
        /// </summary>
        [SerializableProperty]
        public string bindingID { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the stable device protocol ID.
        /// </summary>
        [SerializableProperty]
        public string deviceID { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the physical control ID in that protocol.
        /// </summary>
        [SerializableProperty]
        public string controlID { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the required modifier flags.
        /// </summary>
        [SerializableProperty]
        public KeyModifier modifiers { get; set; }
    }

    private sealed class Document : ISerializable
    {
        /// <summary>
        /// Gets or sets the saved assignments keyed by authored action and binding IDs.
        /// </summary>
        [SerializableProperty]
        public Assignment[] assignments { get; set; } = [];
    }
}

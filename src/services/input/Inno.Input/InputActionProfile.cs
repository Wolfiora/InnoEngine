using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Input;

/// <summary>
/// Stores authored action maps independently of the current session and player overrides.
/// </summary>
[StableTypeID("279ea9e2-887c-4b98-bfde-fcc75d13c05d")]
public sealed class InputActionProfile : AssetObject
{
    /// <summary>
    /// Gets or sets the map descriptions. A session copies them when the profile is installed.
    /// </summary>
    [SerializableProperty]
    public InputActionMap[] maps { get; set; } = [];

    /// <summary>
    /// Validates stable IDs, output shapes and binding settings before installing this profile.
    /// Unknown device and processor IDs remain in the source for diagnosis and recovery.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The profile contains an invalid setting or duplicate ID.
    /// </exception>
    public void Validate()
    {
        if (maps is null) throw new InvalidOperationException("Input action maps cannot be null.");
        var mapIDs = new HashSet<string>(StringComparer.Ordinal);
        var actionIDs = new HashSet<string>(StringComparer.Ordinal);
        foreach (InputActionMap map in maps)
        {
            if (string.IsNullOrWhiteSpace(map.id) || !mapIDs.Add(map.id) || map.actions is null)
            {
                throw new InvalidOperationException($"Invalid or duplicate input action map '{map.id}'.");
            }
            foreach (InputActionDefinition action in map.actions)
            {
                if (string.IsNullOrWhiteSpace(action.id) || !actionIDs.Add(action.id)
                    || !Enum.IsDefined(action.kind) || action.bindings is null
                ) {
                    throw new InvalidOperationException($"Invalid or duplicate input action '{map.id}/{action.id}'.");
                }
                var bindingIDs = new HashSet<string>(StringComparer.Ordinal);
                foreach (InputActionBinding binding in action.bindings)
                {
                    if (!binding.IsValid() || !bindingIDs.Add(binding.id))
                    {
                        throw new InvalidOperationException(
                            $"Invalid or duplicate input binding '{map.id}/{action.id}/{binding.id}'."
                        );
                    }
                }
            }
        }
    }
}

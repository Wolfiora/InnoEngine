using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Input;
using Inno.Input;

namespace Inno.Editor.Assets;

/// <summary>
/// Owns one view's pending rebind target and describes overlapping bindings in the authored draft.
/// </summary>
public sealed class InputBindingCapture
{
    private InputBindingEdit? m_target;

    /// <summary>
    /// Gets whether this capture is waiting for one eligible control.
    /// </summary>
    public bool pending => m_target is not null;

    /// <summary>
    /// Begins listening for one eligible control for the given document revision and binding slot.
    /// </summary>
    /// <param name="assetID">
    /// The persistent profile asset identity.
    /// </param>
    /// <param name="revision">
    /// The profile draft revision displayed to the user.
    /// </param>
    /// <param name="actionID">
    /// The stable action ID.
    /// </param>
    /// <param name="bindingID">
    /// The stable binding slot ID.
    /// </param>
    public void Begin(
        Guid assetID,
        Guid revision,
        string actionID,
        string bindingID
    ) => m_target = new InputBindingEdit { assetID = assetID, revision = revision, actionID = actionID, bindingID = bindingID };

    /// <summary>
    /// Ends listening without editing the draft. Repeated calls are harmless.
    /// </summary>
    public void Cancel() => m_target = null;

    /// <summary>
    /// Completes the pending capture and returns an edit for the original document revision.
    /// </summary>
    /// <param name="deviceID">
    /// The neutral device protocol.
    /// </param>
    /// <param name="controlID">
    /// The observed physical control.
    /// </param>
    /// <param name="modifiers">
    /// The modifiers held when the control activated.
    /// </param>
    /// <returns>
    /// The pending edit, or null if the view was no longer listening.
    /// </returns>
    public InputBindingEdit? Complete(
        string deviceID,
        string controlID,
        KeyModifier modifiers
    ) {
        InputBindingEdit? edit = m_target;
        if (edit is null)
        {
            return null;
        }
        Cancel();
        edit.deviceID = deviceID;
        edit.controlID = controlID;
        edit.modifiers = modifiers;
        return edit;
    }

    internal static IReadOnlyList<string> FindConflicts(InputActionProfile profile)
        => profile.maps
            .SelectMany(map => map.actions.SelectMany(action => action.bindings.Select(binding => (map, action, binding))))
            .Where(entry => entry.binding.deviceID.Length > 0)
            .GroupBy(entry => (entry.binding.deviceID, entry.binding.controlID))
            .Where(group => group.Count() > 1)
            .Select(group => (
                $"{group.Key.deviceID}/{group.Key.controlID}: "
                + string.Join(", ", group.Select(entry => $"{entry.map.id}/{entry.action.id}/{entry.binding.id}"))
            ))
            .ToArray();
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Inno.Editor.Interactions;
using Inno.Input;
using Inno.Scripting.Api;

namespace Inno.Editor.Assets;

public sealed partial class DataAssetDocuments
{
    /// <summary>
    /// Reads a detached Input Action Profile draft for specialized presentation.
    /// </summary>
    /// <param name="assetID">
    /// The persistent identity of the open native asset.
    /// </param>
    /// <returns>
    /// An independent model for presentation and validation.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The open draft is not an Input Action Profile.
    /// </exception>
    [ScriptingApiIgnore]
    public InputActionProfile ReadInputProfile(Guid assetID)
        => m_drafts.Read(assetID) as InputActionProfile
           ?? throw new InvalidOperationException("The open draft is not an Input Action Profile.");

    /// <summary>
    /// Reports physical controls shared by more than one binding, with the exact map, action and slot IDs.
    /// </summary>
    /// <param name="assetID">
    /// The persistent identity of the open profile.
    /// </param>
    /// <returns>
    /// The overlap diagnostics in authored order.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The draft is not a valid Input Action Profile.
    /// </exception>
    [ScriptingApiIgnore]
    public IReadOnlyList<string> GetInputConflicts(Guid assetID)
    {
        InputActionProfile profile = ReadInputProfile(assetID);
        profile.Validate();
        return InputBindingCapture.FindConflicts(profile);
    }

    internal EditorActionResult Apply(
        InputBindingEdit edit,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        AssetDraftDocuments<Inno.Assets.AssetObject>.Draft draft = m_drafts.GetDraft(edit.assetID);
        if (edit.revision != draft.revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The profile changed after binding capture began.");
        }
        InputActionProfile candidate = ReadInputProfile(edit.assetID);
        try
        {
            candidate.Validate();
            InputActionDefinition action = candidate.maps.SelectMany(static map => map.actions)
                .FirstOrDefault(action => action.id == edit.actionID);
            if (action.id is null)
            {
                return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "The profile does not declare the action.");
            }
            int index = Array.FindIndex(action.bindings, binding => binding.id == edit.bindingID);
            if (index < 0)
            {
                return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "The action does not declare the binding slot.");
            }
            InputActionBinding binding = action.bindings[index];
            binding.deviceID = edit.deviceID;
            binding.controlID = edit.controlID;
            binding.modifiers = edit.modifiers;
            action.bindings[index] = binding;
            candidate.Validate();
        }
        catch (InvalidOperationException error)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, error.Message);
        }
        AssetDraftAssignment assignment = m_drafts.CaptureAssignment(edit.assetID, candidate, edit.revision);
        return m_drafts.ApplyEdit(new AssetDraftEdit { entries = [assignment] }, null, cancellationToken);
    }
}

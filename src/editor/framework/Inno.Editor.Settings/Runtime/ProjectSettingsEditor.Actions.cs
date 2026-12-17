using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Interactions;

namespace Inno.Editor.Settings;

public sealed partial class ProjectSettingsEditor
{
    /// <summary>
    /// Gets the owning project settings lifetime identity; pair with revision when staging values.
    /// </summary>
    public Guid ownerID => m_settings.ownerID;

    /// <summary>
    /// Gets the effective settings revision, including contributor and generation changes.
    /// </summary>
    public long revision => m_settings.revision;

    /// <summary>
    /// Reads a detached exact-type project setting without requiring a presentation definition.
    /// </summary>
    /// <param name="id">
    /// Stable runtime setting protocol identity.
    /// </param>
    /// <returns>
    /// Caller-owned current-generation value; missing definitions throw without changing settings.
    /// </returns>
    public ISerializable Get(ProjectSettingID id)
    {
        if (m_sections.FirstOrDefault(item => item.settingID == id) is { } section)
        {
            return Draft(section, includeOverride: true);
        }
        return m_settings.TryClone(id, out ISerializable? value) && value is not null
               ? value
               : throw new InvalidOperationException($"Project setting '{id}' has no active definition.");
    }

    /// <summary>
    /// Copies staged values through the project owner's reference context without publishing overrides.
    /// </summary>
    /// <param name="values">
    /// Detached exact-type values keyed by protocol identity.
    /// </param>
    /// <param name="resets">
    /// Explicit override removals, or null for none.
    /// </param>
    /// <param name="expectedOwnerID">
    /// Owner identity captured before staging began.
    /// </param>
    /// <param name="expectedRevision">
    /// Effective revision captured before staging began; execution rejects intervening changes.
    /// </param>
    /// <returns>
    /// A caller-owned argument for SettingsActionIDs.APPLY_PROJECT.
    /// </returns>
    public ProjectSettingsEdit CaptureEdit(
        IReadOnlyDictionary<ProjectSettingID, ISerializable> values,
        IReadOnlySet<ProjectSettingID>? resets,
        Guid expectedOwnerID,
        long expectedRevision
    ) {
        ArgumentNullException.ThrowIfNull(values);
        return new ProjectSettingsEdit
        {
            ownerID = expectedOwnerID,
            revision = expectedRevision,
            values = values.ToDictionary(
                pair => pair.Key.value,
                pair => (
                    pair.Value is ProjectSettingDraft draft
                    && m_sections.Any(item => item.settingID == pair.Key && item.typeID == draft.typeID)
                    ? draft.data.ToArray()
                    : m_settings.CaptureValue(pair.Key, pair.Value)
                ),
                StringComparer.Ordinal
            ),
            resets = resets?.Select(static id => id.value).ToArray() ?? []
        };
    }

    internal EditorActionAvailability QueryEdit(ProjectSettingsEdit edit)
    {
        if (edit.values is null || edit.resets is null || edit.values.Values.Any(static value => value is null || value.Length == 0)
            || edit.values.Keys.Concat(edit.resets).Any(string.IsNullOrWhiteSpace)
        ) {
            return EditorActionAvailability.Unavailable("Project settings require protocol identities and property bytes.");
        }
        return EditorActionAvailability.available;
    }

    internal EditorActionResult ApplyEdit(ProjectSettingsEdit edit)
    {
        if (edit.ownerID != ownerID || edit.revision != revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Project settings changed after these values were staged.");
        }
        var values = new Dictionary<ProjectSettingID, ISerializable>();
        List<ProjectSettingRecord> isolated = [];
        HashSet<ProjectSettingID> resets = edit.resets.Select(static id => new ProjectSettingID(id)).ToHashSet();
        foreach ((string id, byte[] data) in edit.values)
        {
            var key = new ProjectSettingID(id);
            if (m_sections.FirstOrDefault(item => item.settingID == key) is not { } section)
            {
                values.Add(key, m_settings.RestoreValue(key, data));
            }
            else if (data.AsSpan().SequenceEqual(Draft(section, includeOverride: false).data))
            {
                resets.Add(key);
            }
            else if (!resets.Contains(key))
            {
                isolated.Add(new ProjectSettingRecord(key, section.typeID, data));
            }
        }
        bool changed = ApplyValues(values, resets, isolated);
        return EditorActionResult.SuccessWithValues(new Dictionary<string, string> { ["changed"] = changed ? "true" : "false" });
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Interactions;
using Inno.Extensibility.Reload;

namespace Inno.Editor.Settings;

public sealed partial class ProjectSettingsEditor : IProjectSettingProjection
{
    private SerializationRegistry m_serialization = default!;
    private Section[] m_sections = [];
    private long m_sectionRevision;

    IGenerationChange IProjectSettingProjection.Prepare(
        IReadOnlyList<(string id, Guid typeID, byte[] defaults, string[] sections)> settings
    ) {
        List<Section> candidate = [];
        HashSet<string> paths = m_catalog.snapshot.definitions.Select(item => item.path).ToHashSet(StringComparer.Ordinal);
        HashSet<ProjectSettingID> known = m_catalog.snapshot.definitions.Select(item => item.settingID).ToHashSet();
        foreach ((string id, Guid typeID, byte[] defaults, string[] sections) in settings)
        {
            var key = new ProjectSettingID(id);
            if (!known.Add(key) || typeID == Guid.Empty)
            {
                throw new InvalidDataException($"Duplicate or invalid project setting '{id}'.");
            }
            _ = m_serialization.DecodePropertySnapshots(defaults);
            for (int index = 0; index < sections.Length; index++)
            {
                var section = new Section(typeID, defaults);
                section.BindSettingID(key);
                section.BindSerialization(m_serialization);
                section.BindPlacement(sections[index], index);
                if (!paths.Add(section.path))
                {
                    throw new InvalidDataException($"Duplicate project setting path '{section.path}'.");
                }
                candidate.Add(section);
            }
        }
        return new SectionChange(this, candidate.ToArray());
    }

    private ProjectSettingDraft Draft(
        Section section,
        bool includeOverride
    ) {
        ProjectSettingID id = section.settingID;
        ProjectSettingRecord[] records = m_settings.unavailableSettings.Where(item => item.id == id).ToArray();
        bool hasOverride = m_settings.HasProjectOverride(id);
        ProjectSettingRecord value = includeOverride && hasOverride
                                     ? records.First()
                                     : records.Skip(hasOverride ? 1 : 0).LastOrDefault();
        if (value.id.isValid && value.stableTypeId != section.typeID)
        {
            throw new InvalidDataException($"Project setting '{id}' changed its type identity.");
        }
        return new ProjectSettingDraft(section.typeID, value.id.isValid ? value.propertyData : section.defaults);
    }

    private sealed class Section(
        Guid typeID,
        byte[] defaults
    ) : ProjectSettingEditor<ProjectSettingDraft>
    {
        internal Guid typeID { get; } = typeID;
        internal byte[] defaults { get; } = defaults.ToArray();
    }

    private sealed class SectionChange(
        ProjectSettingsEditor owner,
        Section[] candidate
    ) : IGenerationChange
    {
        private readonly Section[] m_previous = owner.m_sections;
        private readonly long m_revision = owner.m_sectionRevision;

        /// <inheritdoc/>
        public void PrepareForActivation()
        {
            if (owner.m_sections != m_previous)
            {
                throw new InvalidOperationException("Project settings changed during activation.");
            }
        }

        /// <inheritdoc/>
        public void Apply()
        {
            owner.m_sections = candidate;
            owner.m_sectionRevision++;
        }

        /// <inheritdoc/>
        public void Complete() {}

        /// <inheritdoc/>
        public void RollbackStructure()
        {
            owner.m_sections = m_previous;
            owner.m_sectionRevision = m_revision;
        }

        /// <inheritdoc/>
        public void RestorePreviousState() {}
    }
}

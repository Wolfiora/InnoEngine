using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;

namespace Inno.Editor.Settings;

/// <summary>
/// Owns the reloadable Editor presentations and history-aware project override workflow for runtime settings.
/// </summary>
[EditorModule("project-settings-editor", order = int.MinValue + 1)]
public sealed partial class ProjectSettingsEditor : EditorModule
{
    private ProjectSettingEditorCatalog m_catalog = default!;
    private IEditorHistory m_history = default!;
    private ProjectSettingsStore m_settings = default!;

    /// <summary>
    /// Gets the active project setting Editor catalog revision.
    /// </summary>
    public long catalogRevision => m_catalog.snapshot.revision + m_sectionRevision;

    /// <summary>
    /// Gets all active strongly typed project setting presentations.
    /// </summary>
    public IReadOnlyList<ProjectSettingEditor> definitions => m_catalog.snapshot.definitions.Concat(m_sections).ToArray();

    /// <summary>
    /// Creates an isolated editable snapshot for one registered presentation.
    /// </summary>
    /// <param name="definition">
    /// The active presentation whose runtime protocol is requested.
    /// </param>
    /// <returns>
    /// An isolated current-generation value.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="definition"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the runtime setting definition is unavailable.
    /// </exception>
    public ISerializable Get(ProjectSettingEditor definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition is Section section)
        {
            return Draft(section, includeOverride: true);
        }
        if (!m_settings.TryClone(definition.settingID, out ISerializable? setting) || setting is null)
        {
            throw new InvalidOperationException(
                $"Project setting '{definition.settingID}' has no active runtime definition."
            );
        }
        definition.ValidateValue(setting);
        return setting;
    }

    /// <summary>
    /// Creates the composed host and Plugin default without the project override.
    /// </summary>
    /// <param name="definition">
    /// The active presentation whose default is requested.
    /// </param>
    /// <returns>
    /// An isolated composed default value.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="definition"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the runtime setting definition is unavailable.
    /// </exception>
    public ISerializable GetComposedDefault(ProjectSettingEditor definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition is Section section)
        {
            return Draft(section, includeOverride: false);
        }
        if (!m_settings.TryCloneComposedDefault(definition.settingID, out ISerializable? setting) || setting is null)
        {
            throw new InvalidOperationException(
                $"Project setting '{definition.settingID}' has no active runtime definition."
            );
        }
        definition.ValidateValue(setting);
        return setting;
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => m_catalog?.Dispose();

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        TypeCatalog types = context.services.Get<TypeCatalog>();
        ProjectSettingsStore settings = context.services.Get<ProjectSettingsStore>();
        SerializationRegistry serialization = context.services.Get<SerializationRegistry>();
        m_history = interactions.history;
        m_settings = settings;
        m_serialization = serialization;
        m_catalog = new ProjectSettingEditorCatalog(types, serialization);
    }

    internal byte[] CaptureDocument() => m_settings.CaptureDocument();

    internal void ValidateDocument(ReadOnlySpan<byte> document) => m_settings.ValidateDocument(document);

    internal void RestoreFromHistory(ReadOnlySpan<byte> document) => m_settings.RestoreDocument(document);

    /// <summary>
    /// Atomically applies project-authored overrides and records one stable history entry.
    /// </summary>
    /// <param name="values">
    /// Staged exact-type values keyed by stable setting identity.
    /// </param>
    /// <param name="resets">
    /// Setting identities whose project overrides should be removed.
    /// </param>
    /// <param name="isolated">
    /// Neutral replacement values from the current authoring worker.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the project override document changed.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="values"/> is <see langword="null"/>.
    /// </exception>
    private bool ApplyValues(
        IReadOnlyDictionary<ProjectSettingID, ISerializable> values,
        IReadOnlySet<ProjectSettingID>? resets,
        IReadOnlyList<ProjectSettingRecord> isolated
    ) {
        ArgumentNullException.ThrowIfNull(values);
        byte[] before = m_settings.CaptureDocument();
        if (!m_settings.ApplyProjectOverrides(values, resets, isolated))
        {
            return false;
        }
        byte[] after = m_settings.CaptureDocument();
        try
        {
            using EditorHistoryChange change = ProjectSettingsHistory.CreateChange(before, after);
            m_history.RecordApplied("Apply Project Settings", change);
        }
        catch
        {
            m_settings.RestoreDocument(before);
            throw;
        }
        return true;
    }
}

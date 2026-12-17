using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Core.Collections;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Core.Settings;

/// <summary>
/// Composes setting defaults, Plugin contributions, and project overrides atomically.
/// </summary>
public sealed class ProjectSettings : IDisposable
{
    private readonly SettingsDocumentStore<ProjectSettingsDocument> m_documents;
    private readonly ProjectID m_defaultProjectID;
    private readonly SerializationRegistry m_serialization;
    private readonly SerializationContext m_serializationContext;
    private readonly ProjectSettingsRegistry m_registry;
    private readonly Dictionary<ProjectSettingID, ProjectSettingRecord> m_effective = [];
    private ProjectSettingsDocument m_document;
    private bool m_disposed;

    /// <summary>
    /// Loads one project settings document and builds the initial effective snapshot.
    /// </summary>
    /// <param name="documentStore">
    /// The project document source; read-only deployments cannot persist project overrides.
    /// </param>
    /// <param name="types">
    /// The type catalog that owns project setting definitions and composers.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry used for settings documents and contribution payloads.
    /// </param>
    /// <param name="defaultProjectID">
    /// The project namespace used when the document has no authored identity override.
    /// </param>
    /// <param name="serializationContext">
    /// The owner's complete reference resolver context, used for defaults, contributions and returned snapshots.
    /// </param>
    /// <param name="contributors">
    /// Dependency-ordered default contributors.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// A required service or the owner's serialization context is null.
    /// </exception>
    public ProjectSettings(
        IByteDocumentStore documentStore,
        TypeCatalog types,
        SerializationRegistry serialization,
        ProjectID defaultProjectID,
        SerializationContext serializationContext,
        IReadOnlyList<ProjectSettingsContributor>? contributors = null
    ) {
        ArgumentNullException.ThrowIfNull(documentStore);
        ArgumentNullException.ThrowIfNull(types);
        if (!defaultProjectID.isValid)
        {
            throw new ArgumentException("A default Project ID is required.", nameof(defaultProjectID));
        }
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(serializationContext);
        m_serialization = serialization;
        m_serializationContext = serializationContext;
        m_defaultProjectID = defaultProjectID;
        m_registry = new ProjectSettingsRegistry(types);
        m_documents = new SettingsDocumentStore<ProjectSettingsDocument>(
            documentStore,
            serialization,
            static () => new ProjectSettingsDocument(),
            ValidateDocument
        );
        m_document = m_documents.Load();
        Rebuild(contributors ?? [], allowUnresolvedContributions: true);
    }

    /// <summary>
    /// Gets an isolated snapshot of a current-generation setting.
    /// </summary>
    /// <typeparam name="TSetting">
    /// Expected settings contract.
    /// </typeparam>
    /// <param name="id">
    /// Stable setting identifier.
    /// </param>
    /// <returns>
    /// An independently owned snapshot of the effective current-generation value.
    /// </returns>
    /// <exception cref="KeyNotFoundException">
    /// Thrown when no definition exists.
    /// </exception>
    /// <exception cref="InvalidCastException">
    /// Thrown when the definition does not implement the requested contract.
    /// </exception>
    public TSetting Get<TSetting>(ProjectSettingID id)
        where TSetting : class, ISerializable
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!TryClone(id, out ISerializable? value) || value is null)
        {
            throw new KeyNotFoundException($"Project setting '{id}' is not defined.");
        }
        return value as TSetting ?? throw new InvalidCastException(
            $"Project setting '{id}' is '{value.GetType().FullName}', not '{typeof(TSetting).FullName}'."
        );
    }

    /// <summary>
    /// Tries to get an isolated snapshot of a current-generation setting.
    /// </summary>
    /// <typeparam name="TSetting">
    /// Expected settings contract.
    /// </typeparam>
    /// <param name="id">
    /// Stable setting identifier.
    /// </param>
    /// <param name="setting">
    /// Receives an independently owned effective snapshot.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a compatible definition exists.
    /// </returns>
    public bool TryGet<TSetting>(
        ProjectSettingID id,
        out TSetting? setting
    ) where TSetting : class, ISerializable
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!TryClone(id, out ISerializable? value))
        {
            setting = null;
            return false;
        }
        setting = value as TSetting;
        return setting is not null;
    }

    /// <summary>
    /// Captures and validates the project-authored delta as one prospective Plugin contribution.
    /// </summary>
    /// <param name="id">
    /// Stable setting identifier.
    /// </param>
    /// <param name="contributorID">
    /// Stable identity of the Plugin being exported.
    /// </param>
    /// <param name="declaredDependencies">
    /// Direct dependency Plugin IDs declared by the exported Plugin.
    /// </param>
    /// <param name="declaredOverrides">
    /// Dependency Plugin IDs whose owned values may be replaced.
    /// </param>
    /// <param name="contributors">
    /// All currently active dependency-ordered contributors.
    /// </param>
    /// <param name="record">
    /// Receives the normalized semantic Plugin contribution.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the project document contains an effective semantic delta.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a replacement setting depends on an undeclared contributor, or when the authored delta is not
    /// permitted by the declared dependency and override ownership.
    /// </exception>
    public bool TryCapture(
        ProjectSettingID id,
        string contributorID,
        IReadOnlySet<string> declaredDependencies,
        IReadOnlySet<string> declaredOverrides,
        IReadOnlyList<ProjectSettingsContributor> contributors,
        out ProjectSettingRecord record
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(contributorID);
        ArgumentNullException.ThrowIfNull(declaredDependencies);
        ArgumentNullException.ThrowIfNull(declaredOverrides);
        ArgumentNullException.ThrowIfNull(contributors);
        if (!declaredOverrides.All(declaredDependencies.Contains))
        {
            throw new ArgumentException("Every explicit override must identify a direct dependency.", nameof(declaredOverrides));
        }
        ValidateContributorOrder(contributors);
        ProjectSettingsRegistry.Snapshot registry = m_registry.settings;
        if (!registry.TryGet(id, out ProjectSettingsRegistry.Definition? definition))
        {
            record = default;
            return false;
        }
        if (!definition.allowPluginContributions)
        {
            record = default;
            return false;
        }
        ProjectSettingRecord? projectRecord = FindRecord(m_document.overrides, id);
        if (projectRecord is not ProjectSettingRecord authored)
        {
            record = default;
            return false;
        }
        ValidateRecord(id, definition, authored);

        if (contributors.Any(contributor => string.Equals(contributor.id, contributorID, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"Cannot export Plugin '{contributorID}' while a Plugin with the same ID is active."
            );
        }
        var prospective = new ProjectSettingsContributor(
            contributorID,
            declaredDependencies,
            declaredOverrides,
            [authored]
        );
        ProjectSettingsContributor[] validationContributors = [.. contributors, prospective];
        _ = ComposeSetting(id, definition, validationContributors, projectRecord: null);

        IReadOnlySet<string> closure = ExpandContributorClosure(declaredDependencies, contributors);
        ProjectSettingsContributor[] baselineContributors = contributors
            .Where(contributor => closure.Contains(contributor.id))
            .ToArray();
        ISerializable baseline = ComposeSetting(id, definition, baselineContributors, projectRecord: null);
        ProjectSettingsContributor[] candidateContributors =
        [
            .. baselineContributors,
            prospective
        ];
        ISerializable candidate = ComposeSetting(id, definition, candidateContributors, projectRecord: null);
        return TryCreateRecord(id, definition, baseline, candidate, out record);
    }

    /// <summary>
    /// Gets whether the project document explicitly contributes to one setting protocol.
    /// </summary>
    /// <param name="id">
    /// Stable setting identifier.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a project contribution record exists.
    /// </returns>
    public bool HasProjectOverride(ProjectSettingID id)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_document.overrides.Any(candidate => candidate.id == id);
    }

    /// <summary>
    /// Creates an isolated editable copy of one effective setting.
    /// </summary>
    /// <param name="id">
    /// Stable setting identifier.
    /// </param>
    /// <param name="setting">
    /// Receives a generation-local editable copy.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the setting is defined.
    /// </returns>
    public bool TryClone(
        ProjectSettingID id,
        out ISerializable? setting
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!m_effective.TryGetValue(id, out ProjectSettingRecord value)
            || !m_registry.settings.TryGet(id, out ProjectSettingsRegistry.Definition? definition)
            || definition.stableTypeID != value.stableTypeId
        ) {
            setting = null;
            return false;
        }
        setting = definition.Create();
        _ = m_serialization.RestorePropertiesData(setting, value.propertyData, context: m_serializationContext);
        return true;
    }

    /// <summary>
    /// Creates an isolated copy composed without the project-authored contribution.
    /// </summary>
    /// <param name="id">
    /// Stable setting identifier.
    /// </param>
    /// <param name="contributors">
    /// Dependency-ordered Plugin default contributors.
    /// </param>
    /// <param name="setting">
    /// Receives the composed default value.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the setting is defined.
    /// </returns>
    public bool TryCloneComposedDefault(
        ProjectSettingID id,
        IReadOnlyList<ProjectSettingsContributor> contributors,
        out ISerializable? setting
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(contributors);
        ValidateContributorOrder(contributors);
        if (!m_registry.settings.TryGet(id, out ProjectSettingsRegistry.Definition? definition))
        {
            setting = null;
            return false;
        }
        setting = ComposeSetting(id, definition, contributors, projectRecord: null);
        return true;
    }

    /// <summary>
    /// Captures the native project contribution document.
    /// </summary>
    /// <returns>
    /// A newly owned native document payload.
    /// </returns>
    public byte[] CaptureDocument()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_documents.Capture(m_document);
    }

    /// <summary>
    /// Atomically rebuilds effective settings for a new extension generation.
    /// </summary>
    /// <param name="contributors">
    /// Dependency-ordered default contributors.
    /// </param>
    /// <param name="allowUnresolvedContributions">
    /// Whether contributions awaiting Plugin type activation are retained but skipped.
    /// </param>
    public void Rebuild(
        IReadOnlyList<ProjectSettingsContributor> contributors,
        bool allowUnresolvedContributions = false
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(contributors);
        ValidateContributorOrder(contributors);
        ProjectSettingsRegistry.Snapshot registry = m_registry.settings;
        foreach (ProjectSettingsContributor contributor in contributors)
        {
            foreach (ProjectSettingRecord setting in contributor.settings)
            {
                if (!registry.TryGet(setting.id, out ProjectSettingsRegistry.Definition? definition))
                {
                    if (!allowUnresolvedContributions)
                    {
                        throw new InvalidOperationException($"Project setting '{setting.id}' has no active definition.");
                    }
                    continue;
                }
                if (!definition.allowPluginContributions)
                {
                    throw new InvalidOperationException(
                        $"Project setting '{setting.id}' does not accept Plugin contributions."
                    );
                }
            }
        }

        var candidate = new Dictionary<ProjectSettingID, ProjectSettingRecord>();
        foreach ((ProjectSettingID id, ProjectSettingsRegistry.Definition definition) in registry.definitions)
        {
            ProjectSettingRecord? projectRecord = FindRecord(m_document.overrides, id);
            ISerializable value = ComposeSetting(id, definition, contributors, projectRecord);
            candidate.Add(
                id,
                new ProjectSettingRecord(
                    id,
                    definition.stableTypeID,
                    m_serialization.CapturePropertiesData(value, m_serializationContext)
                )
            );
        }

        m_effective.Clear();
        foreach ((ProjectSettingID id, ProjectSettingRecord value) in candidate)
        {
            m_effective.Add(id, value);
        }
    }

    /// <summary>
    /// Persists one project-authored semantic contribution and rebuilds the effective value.
    /// </summary>
    /// <param name="id">
    /// Stable setting identifier.
    /// </param>
    /// <param name="value">
    /// Current generation setting value.
    /// </param>
    /// <param name="contributors">
    /// Dependency-ordered defaults used to rebuild.
    /// </param>
    public void SetProjectOverride(
        ProjectSettingID id,
        ISerializable value,
        IReadOnlyList<ProjectSettingsContributor> contributors
    ) => _ = ApplyProjectOverrides(
        new Dictionary<ProjectSettingID, ISerializable> { [id] = value },
        resets: null,
        contributors
    );

    /// <summary>
    /// Applies multiple project contributions and removals as one atomic document update.
    /// </summary>
    /// <param name="values">
    /// Complete authored values keyed by stable setting identity.
    /// </param>
    /// <param name="resets">
    /// Setting identities whose project-authored contributions are removed.
    /// </param>
    /// <param name="contributors">
    /// Dependency-ordered defaults used to rebuild effective values.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the project document changed.
    /// </returns>
    public bool ApplyProjectOverrides(
        IReadOnlyDictionary<ProjectSettingID, ISerializable> values,
        IReadOnlySet<ProjectSettingID>? resets,
        IReadOnlyList<ProjectSettingsContributor> contributors
    ) => ApplyProjectOverrides(values, resets, contributors, null, allowUnresolvedContributions: false);

    /// <summary>
    /// Atomically restores a native project settings document.
    /// </summary>
    /// <param name="document">
    /// Native document bytes.
    /// </param>
    /// <param name="contributors">
    /// Dependency-ordered defaults used to rebuild effective values.
    /// </param>
    public void RestoreDocument(
        ReadOnlySpan<byte> document,
        IReadOnlyList<ProjectSettingsContributor> contributors
    ) => RestoreDocument(document, contributors, allowUnresolvedContributions: false);

    /// <summary>
    /// Releases registry snapshots and generation-local setting objects.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_effective.Clear();
        m_registry.Dispose();
        m_disposed = true;
    }

    internal bool ApplyProjectOverrides(
        IReadOnlyDictionary<ProjectSettingID, ISerializable> values,
        IReadOnlySet<ProjectSettingID>? resets,
        IReadOnlyList<ProjectSettingsContributor> contributors,
        IReadOnlyList<ProjectSettingRecord>? isolated,
        bool allowUnresolvedContributions
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(contributors);
        ValidateContributorOrder(contributors);

        ProjectSettingsRegistry.Snapshot registry = m_registry.settings;
        Dictionary<ProjectSettingID, ProjectSettingRecord> records = m_document.overrides.ToDictionary(static record => record.id);
        bool changed = false;
        if (resets is not null)
        {
            foreach (ProjectSettingID id in resets)
            {
                changed |= records.Remove(id);
            }
        }

        foreach ((ProjectSettingID id, ISerializable value) in values)
        {
            ArgumentNullException.ThrowIfNull(value);
            if (resets?.Contains(id) == true)
            {
                continue;
            }
            if (!registry.TryGet(id, out ProjectSettingsRegistry.Definition? definition)
                || definition.runtimeType != value.GetType()
            ) {
                throw new ArgumentException($"Value type does not match project setting '{id}'.", nameof(values));
            }
            ISerializable baseline = ComposeSetting(id, definition, contributors, projectRecord: null);
            if (!TryCreateRecord(id, definition, baseline, value, out ProjectSettingRecord candidate))
            {
                changed |= records.Remove(id);
                continue;
            }
            if (records.TryGetValue(id, out ProjectSettingRecord current) && RecordsEqual(current, candidate))
            {
                continue;
            }
            records[id] = candidate;
            changed = true;
        }

        HashSet<ProjectSettingID> seen = [];
        foreach (ProjectSettingRecord item in isolated ?? [])
        {
            if (registry.TryGet(item.id, out _) || values.ContainsKey(item.id) || resets?.Contains(item.id) == true
                || !seen.Add(item.id) || item.stableTypeId == Guid.Empty || !item.id.isValid
            ) {
                throw new ArgumentException($"Unexpected isolated project setting '{item.id}'.", nameof(isolated));
            }
            _ = m_serialization.DecodePropertySnapshots(item.propertyData);
            if (records.TryGetValue(item.id, out ProjectSettingRecord existing))
            {
                if (existing.stableTypeId != item.stableTypeId)
                {
                    throw new InvalidDataException($"Project setting '{item.id}' has an incompatible type identity.");
                }
                if (RecordsEqual(existing, item))
                {
                    continue;
                }
            }
            records[item.id] = new ProjectSettingRecord(item.id, item.stableTypeId, item.propertyData);
            changed = true;
        }

        if (!changed)
        {
            return false;
        }
        var candidateDocument = new ProjectSettingsDocument
        {
            overrides = records.Values
                .OrderBy(static record => record.id.value, StringComparer.Ordinal)
                .ToArray()
        };
        ReplaceDocument(candidateDocument, contributors, allowUnresolvedContributions);
        return true;
    }

    internal void RestoreDocument(
        ReadOnlySpan<byte> document,
        IReadOnlyList<ProjectSettingsContributor> contributors,
        bool allowUnresolvedContributions
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(contributors);
        ProjectSettingsDocument candidate = m_documents.Deserialize(document);
        ReplaceDocument(candidate, contributors, allowUnresolvedContributions);
    }

    internal ProjectSettingRecord[] CaptureEffective()
        => m_effective.Values.Select(static record => new ProjectSettingRecord(
            record.id,
            record.stableTypeId,
            record.propertyData
        )).ToArray();

    internal void RestoreEffective(IEnumerable<ProjectSettingRecord> records)
    {
        m_effective.Clear();
        foreach (ProjectSettingRecord record in records)
        {
            m_effective.Add(record.id, new ProjectSettingRecord(record.id, record.stableTypeId, record.propertyData));
        }
    }

    internal IReadOnlyList<ProjectSettingRecord> GetUnavailable(IReadOnlyList<ProjectSettingsContributor> contributors)
        => Array.AsReadOnly(
            m_document.overrides.Concat(contributors.SelectMany(static item => item.settings))
                .Where(record => !m_registry.settings.TryGet(record.id, out _))
                .Select(static record => new ProjectSettingRecord(record.id, record.stableTypeId, record.propertyData))
                .ToArray()
        );

    internal static void ValidateContributorOrder(IReadOnlyList<ProjectSettingsContributor> contributors)
    {
        DependencyGraph<string> graph = CreateContributorGraph(contributors);
        IReadOnlyList<string> ordered;
        try
        {
            ordered = graph.TopologicalSort();
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidOperationException($"Project settings contributors are cyclic. {exception.Message}", exception);
        }
        if (!contributors.Select(static contributor => contributor.id).SequenceEqual(ordered, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("Project settings contributors are not dependency-ordered.");
        }
    }

    private ISerializable ComposeSetting(
        ProjectSettingID id,
        ProjectSettingsRegistry.Definition definition,
        IReadOnlyList<ProjectSettingsContributor> contributors,
        ProjectSettingRecord? projectRecord
    ) {
        if (definition.composer is null)
        {
            return ComposeReplacement(id, definition, contributors, projectRecord);
        }

        List<ProjectSettingCompositionEntry> entries = [];
        foreach (ProjectSettingsContributor contributor in contributors)
        {
            ProjectSettingRecord? record = FindRecord(contributor, id);
            if (record is not ProjectSettingRecord contribution)
            {
                continue;
            }
            ValidateRecord(id, definition, contribution);
            entries.Add(
                new ProjectSettingCompositionEntry(
                    new ProjectSettingContributionContext(
                        contributor.id,
                        ProjectSettingContributionSource.Plugin,
                        contributor.dependencies.ToHashSet(StringComparer.Ordinal),
                        contributor.overrides.ToHashSet(StringComparer.Ordinal)
                    ),
                    contribution.propertyData
                )
            );
        }
        if (projectRecord is ProjectSettingRecord project)
        {
            ValidateRecord(id, definition, project);
            entries.Add(
                new ProjectSettingCompositionEntry(
                    new ProjectSettingContributionContext(
                        "project",
                        ProjectSettingContributionSource.Project,
                        new HashSet<string>(StringComparer.Ordinal),
                        new HashSet<string>(StringComparer.Ordinal)
                    ),
                    project.propertyData
                )
            );
        }
        return definition.composer.Compose(
            m_serialization,
            m_serializationContext,
            CreateHostDefault(id, definition),
            entries
        );
    }

    private ISerializable CreateHostDefault(
        ProjectSettingID id,
        ProjectSettingsRegistry.Definition definition
    ) {
        ISerializable value = definition.Create();
        if (id == ProjectIdentitySettings.settingID && value is ProjectIdentitySettings identity)
        {
            identity.projectId = m_defaultProjectID.value;
        }
        return value;
    }

    private ISerializable ComposeReplacement(
        ProjectSettingID id,
        ProjectSettingsRegistry.Definition definition,
        IReadOnlyList<ProjectSettingsContributor> contributors,
        ProjectSettingRecord? projectRecord
    ) {
        string owner = "host";
        ProjectSettingRecord? selected = null;
        foreach (ProjectSettingsContributor contributor in contributors)
        {
            ProjectSettingRecord? record = FindRecord(contributor, id);
            if (record is not ProjectSettingRecord contribution)
            {
                continue;
            }
            ValidateRecord(id, definition, contribution);
            if (owner != "host"
                && (!contributor.dependencies.Contains(owner, StringComparer.Ordinal)
                    || !contributor.overrides.Contains(owner, StringComparer.Ordinal))
            ) {
                throw new InvalidOperationException(
                    $"Settings contributors '{owner}' and '{contributor.id}' conflict on '{id}'."
                );
            }
            owner = contributor.id;
            selected = contribution;
        }
        if (projectRecord is ProjectSettingRecord project)
        {
            ValidateRecord(id, definition, project);
            selected = project;
        }

        ISerializable result = CreateHostDefault(id, definition);
        if (selected is ProjectSettingRecord value)
        {
            _ = m_serialization.RestorePropertiesData(result, value.propertyData, context: m_serializationContext);
        }
        return result;
    }

    private bool TryCreateRecord(
        ProjectSettingID id,
        ProjectSettingsRegistry.Definition definition,
        ISerializable baseline,
        ISerializable value,
        out ProjectSettingRecord record
    ) {
        if (definition.runtimeType != baseline.GetType() || definition.runtimeType != value.GetType())
        {
            throw new ArgumentException($"Value type does not match project setting '{id}'.", nameof(value));
        }

        byte[] payload;
        if (definition.composer is null)
        {
            byte[] baselineData = m_serialization.CapturePropertiesData(baseline, m_serializationContext);
            payload = m_serialization.CapturePropertiesData(value, m_serializationContext);
            if (baselineData.AsSpan().SequenceEqual(payload))
            {
                record = default;
                return false;
            }
        }
        else if (!definition.composer.TryCapture(m_serialization, m_serializationContext, baseline, value, out payload))
        {
            record = default;
            return false;
        }
        record = new ProjectSettingRecord(id, definition.stableTypeID, payload);
        return true;
    }

    private void ReplaceDocument(
        ProjectSettingsDocument candidate,
        IReadOnlyList<ProjectSettingsContributor> contributors,
        bool allowUnresolvedContributions
    ) {
        ArgumentNullException.ThrowIfNull(candidate);
        ProjectSettingsDocument previous = m_document;
        byte[] previousBytes = m_documents.Capture(previous);
        m_documents.Save(candidate);
        m_document = candidate;
        try
        {
            Rebuild(contributors, allowUnresolvedContributions);
        }
        catch
        {
            m_document = previous;
            m_documents.Restore(previousBytes);
            Rebuild(contributors, allowUnresolvedContributions);
            throw;
        }
    }

    private static ProjectSettingRecord? FindRecord(
        ProjectSettingsContributor contributor,
        ProjectSettingID id
    ) => FindRecord(contributor.settings, id);

    private static ProjectSettingRecord? FindRecord(
        IEnumerable<ProjectSettingRecord> records,
        ProjectSettingID id
    ) {
        ProjectSettingRecord? result = null;
        foreach (ProjectSettingRecord record in records)
        {
            if (record.id != id)
            {
                continue;
            }
            if (result is not null)
            {
                throw new InvalidOperationException($"Project setting '{id}' is contributed more than once by one owner.");
            }
            result = record;
        }
        return result;
    }

    private static IReadOnlySet<string> ExpandContributorClosure(
        IReadOnlySet<string> directDependencies,
        IReadOnlyList<ProjectSettingsContributor> contributors
    ) {
        Dictionary<string, ProjectSettingsContributor> byID = contributors.ToDictionary(
            static contributor => contributor.id,
            StringComparer.Ordinal
        );
        var result = new HashSet<string>(StringComparer.Ordinal);
        DependencyGraph<string> graph = CreateContributorGraph(contributors);
        foreach (string id in directDependencies)
        {
            if (!byID.ContainsKey(id))
            {
                throw new InvalidOperationException($"Declared Plugin dependency '{id}' is not active.");
            }
            result.Add(id);
            result.UnionWith(graph.GetDependencies(id, recursive: true));
        }
        return result;
    }

    private static DependencyGraph<string> CreateContributorGraph(IReadOnlyList<ProjectSettingsContributor> contributors)
    {
        var graph = new DependencyGraph<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (ProjectSettingsContributor contributor in contributors)
        {
            if (!ids.Add(contributor.id))
            {
                throw new InvalidOperationException($"Settings contributor '{contributor.id}' is declared more than once.");
            }
            graph.AddNode(contributor.id);
        }
        foreach (ProjectSettingsContributor contributor in contributors)
        {
            foreach (string dependency in contributor.dependencies)
            {
                if (!ids.Contains(dependency))
                {
                    throw new InvalidOperationException(
                        $"Settings contributor '{contributor.id}' requires inactive dependency '{dependency}'."
                    );
                }
                graph.AddDependency(contributor.id, dependency);
            }
        }
        return graph;
    }

    private static bool RecordsEqual(
        ProjectSettingRecord left,
        ProjectSettingRecord right
    ) => left.id == right.id
         && left.stableTypeId == right.stableTypeId
         && (left.propertyData ?? []).AsSpan().SequenceEqual(right.propertyData ?? []);

    private static void ValidateRecord(
        ProjectSettingID id,
        ProjectSettingsRegistry.Definition definition,
        ProjectSettingRecord record
    ) {
        if (record.stableTypeId != definition.stableTypeID)
        {
            throw new InvalidOperationException($"Project setting '{id}' has an incompatible stable type.");
        }
        if (record.propertyData is null || record.propertyData.Length == 0)
        {
            throw new InvalidOperationException($"Project setting '{id}' contains an empty contribution payload.");
        }
    }

    private static void ValidateDocument(ProjectSettingsDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.overrides is null)
        {
            throw new InvalidDataException("A project Settings document requires an override collection.");
        }
    }
}

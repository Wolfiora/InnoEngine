using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Core.Settings;

/// <summary>
/// Owns one project's effective settings, contributors, persistence, and generation revision.
/// </summary>
public sealed partial class ProjectSettingsStore : IDisposable, IProjectSettingsLookup
{
    private readonly ProjectSettingsExecutionContext m_settingsScope = new();
    private readonly object m_sync = new();
    private readonly SerializationRegistry m_serialization;
    private readonly SerializationContext m_serializationContext;
    private IReadOnlyList<ProjectSettingsContributor> m_contributors = [];
    private ProjectSettings? m_current;
    private bool m_allowUnresolvedContributions;
    private long m_revision;

    /// <summary>
    /// Creates a project settings store from one type and serialization generation owner.
    /// </summary>
    /// <param name="documentStore">
    /// The borrowed document boundary; writable authoring and read-only runtime sources use the same protocol.
    /// </param>
    /// <param name="types">
    /// The type catalog that owns setting definitions and composers.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry used for documents and contribution payloads.
    /// </param>
    /// <param name="defaultProjectID">
    /// The project namespace used until an authored identity override is saved.
    /// </param>
    /// <param name="serializationContext">
    /// The owner's complete resolver context; settings never construct a partial reference context themselves.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a service dependency is null.
    /// </exception>
    public ProjectSettingsStore(
        IByteDocumentStore documentStore,
        TypeCatalog types,
        SerializationRegistry serialization,
        ProjectID defaultProjectID,
        SerializationContext serializationContext
    ) {
        ArgumentNullException.ThrowIfNull(documentStore);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(serializationContext);
        m_serialization = serialization;
        m_serializationContext = serializationContext;
        m_current = new ProjectSettings(documentStore, types, serialization, defaultProjectID, serializationContext);
        m_revision = 1;
    }

    /// <summary>
    /// Gets the unique, non-persistent lifetime identity used with the effective snapshot revision.
    /// </summary>
    public Guid ownerID { get; } = Guid.NewGuid();

    /// <summary>
    /// Gets detached neutral contributions whose setting definitions are currently Missing.
    /// </summary>
    [ScriptingApiIgnore]
    public IReadOnlyList<ProjectSettingRecord> unavailableSettings
    {
        get
        {
            lock (m_sync)
            {
                return RequireCurrent().GetUnavailable(m_contributors);
            }
        }
    }

    /// <summary>
    /// Gets the current project namespace.
    /// </summary>
    public ProjectID projectID => Get<ProjectIdentitySettings>(ProjectIdentitySettings.settingID).id;

    /// <summary>
    /// Gets whether project settings are initialized.
    /// </summary>
    public bool isInitialized
    {
        get
        {
            lock (m_sync)
            {
                return m_current is not null;
            }
        }
    }

    /// <summary>
    /// Gets the revision of the active effective settings snapshot.
    /// Runtime extensions may compare this value without registering reload-unsafe static delegates.
    /// </summary>
    /// <remarks>
    /// Pair this value with ownerId. Successful updates advance the revision; a failed generation transaction
    /// restores the previous revision with its effective values. Candidate revisions are not durable identities.
    /// </remarks>
    public long revision
    {
        get
        {
            lock (m_sync)
            {
                return m_revision;
            }
        }
    }

    /// <summary>
    /// Creates a five-phase settings change for the host's shared generation transaction.
    /// </summary>
    /// <returns>
    /// An owner-thread change that captures neutral effective values before publication, rebuilds against candidate
    /// types, and restores exact previous values and contributors without writing the project document on rollback.
    /// </returns>
    [ScriptingApiIgnore]
    public IGenerationChange CreateReloadChange() => new SettingsChange(this);

    /// <summary>
    /// Qualifies one local name under the current project namespace.
    /// </summary>
    /// <param name="name">
    /// The local display name.
    /// </param>
    /// <returns>
    /// The canonical <c>projectId.name</c> identity.
    /// </returns>
    public ProjectScopedID QualifyID(string name) => projectID.Qualify(ProjectLocalID.FromName(name));

    /// <summary>
    /// Binds this settings store to the current asynchronous script execution context.
    /// </summary>
    /// <returns>
    /// A strict last-in-first-out execution scope owned by the caller.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown after this settings store has been disposed.
    /// </exception>
    public IDisposable EnterExecutionScope()
    {
        lock (m_sync)
        {
            _ = RequireCurrent();
            return m_settingsScope.EnterScope(this);
        }
    }

    /// <summary>
    /// Gets an isolated effective setting snapshot from the active extension generation.
    /// </summary>
    /// <typeparam name="TSetting">
    /// Expected setting contract.
    /// </typeparam>
    /// <param name="id">
    /// Stable setting protocol identity.
    /// </param>
    /// <returns>
    /// An independently owned effective setting snapshot.
    /// </returns>
    public TSetting Get<TSetting>(ProjectSettingID id)
        where TSetting : class, ISerializable
    {
        lock (m_sync)
        {
            return RequireCurrent().Get<TSetting>(id);
        }
    }

    /// <summary>
    /// Tries to get an isolated effective setting snapshot from the active extension generation.
    /// </summary>
    /// <typeparam name="TSetting">
    /// Expected setting contract.
    /// </typeparam>
    /// <param name="id">
    /// Stable setting protocol identity.
    /// </param>
    /// <param name="setting">
    /// Receives an independently owned effective snapshot when available.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a compatible setting exists.
    /// </returns>
    public bool TryGet<TSetting>(
        ProjectSettingID id,
        out TSetting? setting
    ) where TSetting : class, ISerializable
    {
        lock (m_sync)
        {
            if (m_current is null)
            {
                setting = null;
                return false;
            }
            return m_current.TryGet(id, out setting);
        }
    }

    /// <summary>
    /// Gets whether the active project document explicitly overrides one setting protocol.
    /// </summary>
    /// <param name="id">
    /// Stable setting protocol identity.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the project owns an override record.
    /// </returns>
    [ScriptingApiIgnore]
    public bool HasProjectOverride(ProjectSettingID id)
    {
        lock (m_sync)
        {
            return RequireCurrent().HasProjectOverride(id);
        }
    }

    /// <summary>
    /// Captures one normalized Plugin setting contribution from the project-authored delta.
    /// </summary>
    /// <param name="id">
    /// Stable setting protocol identity.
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
    /// <param name="record">
    /// Receives the normalized semantic contribution payload.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the project document contains an effective semantic delta.
    /// </returns>
    [ScriptingApiIgnore]
    public bool TryCapture(
        ProjectSettingID id,
        string contributorID,
        IReadOnlySet<string> declaredDependencies,
        IReadOnlySet<string> declaredOverrides,
        out ProjectSettingRecord record
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(contributorID);
        ArgumentNullException.ThrowIfNull(declaredDependencies);
        ArgumentNullException.ThrowIfNull(declaredOverrides);
        lock (m_sync)
        {
            return RequireCurrent().TryCapture(
                id,
                contributorID,
                declaredDependencies,
                declaredOverrides,
                m_contributors,
                out record
            );
        }
    }

    /// <summary>
    /// Creates an isolated editable copy of one effective setting.
    /// </summary>
    /// <param name="id">
    /// Stable setting protocol identity.
    /// </param>
    /// <param name="setting">
    /// Receives an isolated native setting object.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the setting is defined.
    /// </returns>
    [ScriptingApiIgnore]
    public bool TryClone(
        ProjectSettingID id,
        out ISerializable? setting
    ) {
        lock (m_sync)
        {
            if (m_current is null)
            {
                setting = null;
                return false;
            }
            return m_current.TryClone(id, out setting);
        }
    }

    /// <summary>
    /// Creates an isolated setting value without the project-authored override.
    /// </summary>
    /// <param name="id">
    /// Stable setting protocol identity.
    /// </param>
    /// <param name="setting">
    /// Receives the composed host and Plugin default value.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the setting is defined.
    /// </returns>
    [ScriptingApiIgnore]
    public bool TryCloneComposedDefault(
        ProjectSettingID id,
        out ISerializable? setting
    ) {
        lock (m_sync)
        {
            if (m_current is null)
            {
                setting = null;
                return false;
            }
            return m_current.TryCloneComposedDefault(id, m_contributors, out setting);
        }
    }

    /// <summary>
    /// Captures the current native project override document.
    /// </summary>
    /// <returns>
    /// A newly owned native document payload.
    /// </returns>
    [ScriptingApiIgnore]
    public byte[] CaptureDocument()
    {
        lock (m_sync)
        {
            return RequireCurrent().CaptureDocument();
        }
    }

    /// <summary>
    /// Rebuilds settings for one dependency-ordered extension generation.
    /// </summary>
    /// <param name="contributors">
    /// Host and Plugin default contributions.
    /// </param>
    [ScriptingApiIgnore]
    public void Rebuild(IReadOnlyList<ProjectSettingsContributor> contributors)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        lock (m_sync)
        {
            RequireCurrent().Rebuild(contributors);
            m_contributors = contributors.ToArray();
            m_allowUnresolvedContributions = false;
            m_revision++;
        }
    }

    /// <summary>
    /// Publishes dependency-ordered default contributors for the next current-generation rebuild without
    /// constructing setting instances from types that may still be awaiting assembly activation.
    /// </summary>
    /// <param name="contributors">
    /// Complete dependency-ordered contributor snapshot.
    /// </param>
    [ScriptingApiIgnore]
    public void SetContributors(IReadOnlyList<ProjectSettingsContributor> contributors)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        ProjectSettingsContributor[] snapshot = contributors.ToArray();
        ProjectSettings.ValidateContributorOrder(snapshot);
        lock (m_sync)
        {
            _ = RequireCurrent();
            m_contributors = snapshot;
            m_allowUnresolvedContributions = false;
        }
    }

    /// <summary>
    /// Rebuilds effective settings after the active type catalog changes.
    /// </summary>
    /// <param name="allowUnresolvedContributions">
    /// Whether Plugin contributions awaiting type activation are skipped.
    /// </param>
    [ScriptingApiIgnore]
    public void RebuildCurrent(bool allowUnresolvedContributions = false)
    {
        lock (m_sync)
        {
            RequireCurrent().Rebuild(m_contributors, allowUnresolvedContributions);
            // Document edits and History must preserve the policy of this accepted generation.
            m_allowUnresolvedContributions = allowUnresolvedContributions;
            m_revision++;
        }
    }

    /// <summary>
    /// Persists one project-authored override through the native settings document.
    /// </summary>
    /// <param name="id">
    /// Stable setting protocol identity.
    /// </param>
    /// <param name="value">
    /// Current generation setting value.
    /// </param>
    /// <param name="contributors">
    /// Current dependency-ordered default contributions.
    /// </param>
    [ScriptingApiIgnore]
    public void SetProjectOverride(
        ProjectSettingID id,
        ISerializable value,
        IReadOnlyList<ProjectSettingsContributor> contributors
    ) {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(contributors);
        lock (m_sync)
        {
            RequireCurrent().SetProjectOverride(id, value, contributors);
            m_revision++;
        }
    }

    /// <summary>
    /// Applies a native batch of project-authored overrides and removals.
    /// </summary>
    /// <param name="values">
    /// Setting values keyed by stable protocol identity.
    /// </param>
    /// <param name="resets">
    /// Setting identities whose project overrides are removed.
    /// </param>
    /// <param name="isolated">
    /// Complete replacement records validated by the authoring generation for types absent from this process.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the native document changed.
    /// </returns>
    [ScriptingApiIgnore]
    public bool ApplyProjectOverrides(
        IReadOnlyDictionary<ProjectSettingID, ISerializable> values,
        IReadOnlySet<ProjectSettingID>? resets = null,
        IReadOnlyList<ProjectSettingRecord>? isolated = null
    ) {
        ArgumentNullException.ThrowIfNull(values);
        lock (m_sync)
        {
            bool changed = RequireCurrent().ApplyProjectOverrides(
                values,
                resets,
                m_contributors,
                isolated,
                m_allowUnresolvedContributions
            );
            if (changed)
            {
                m_revision++;
            }
            return changed;
        }
    }

    /// <summary>
    /// Restores a previously captured native project settings document.
    /// </summary>
    /// <param name="document">
    /// Native project settings bytes.
    /// </param>
    [ScriptingApiIgnore]
    public void RestoreDocument(ReadOnlySpan<byte> document)
    {
        lock (m_sync)
        {
            RequireCurrent().RestoreDocument(document, m_contributors, m_allowUnresolvedContributions);
            m_revision++;
        }
    }

    /// <summary>
    /// Validates one native project settings document without changing active state.
    /// </summary>
    /// <param name="document">
    /// Native project settings bytes.
    /// </param>
    [ScriptingApiIgnore]
    public void ValidateDocument(ReadOnlySpan<byte> document) => _ = m_serialization.Deserialize<ProjectSettingsDocument>(document);

    /// <summary>
    /// Shuts down settings and releases generation-scoped values.
    /// </summary>
    [ScriptingApiIgnore]
    public void Dispose()
    {
        lock (m_sync)
        {
            m_current?.Dispose();
            m_current = null;
            m_contributors = [];
            m_revision++;
        }
        GC.SuppressFinalize(this);
    }

    private ProjectSettings RequireCurrent()
        => m_current ?? throw new InvalidOperationException("ProjectSettingsStore is not initialized.");

    private sealed class SettingsChange(ProjectSettingsStore owner) : IGenerationChange
    {
        private ProjectSettingRecord[]? m_previous;
        private IReadOnlyList<ProjectSettingsContributor> m_contributors = [];
        private bool m_allowUnresolvedContributions;
        private long m_revision;

        /// <summary>
        /// Prepares candidate state without changing the active generation.
        /// </summary>
        public void PrepareForActivation()
        {
            lock (owner.m_sync)
            {
                if (m_previous is not null)
                {
                    throw new InvalidOperationException("Settings change was already prepared.");
                }
                m_previous = owner.RequireCurrent().CaptureEffective();
                m_contributors = owner.m_contributors.ToArray();
                m_allowUnresolvedContributions = owner.m_allowUnresolvedContributions;
                m_revision = owner.m_revision;
            }
        }

        /// <summary>
        /// Applies the prepared state at the caller-controlled commit point.
        /// </summary>
        public void Apply()
        {
            if (m_previous is null)
            {
                throw new InvalidOperationException("Settings change was not prepared.");
            }
            owner.RebuildCurrent(allowUnresolvedContributions: true);
        }

        /// <summary>
        /// Completes the committed operation and releases temporary state.
        /// </summary>
        public void Complete()
        {
            m_previous = null;
            m_contributors = [];
        }

        /// <summary>
        /// Restores the state that existed before candidate activation began.
        /// </summary>
        public void RollbackStructure() {}

        /// <summary>
        /// Restores the state that existed before candidate activation began.
        /// </summary>
        public void RestorePreviousState()
        {
            if (m_previous is null)
            {
                return;
            }
            lock (owner.m_sync)
            {
                owner.RequireCurrent().RestoreEffective(m_previous);
                owner.m_contributors = m_contributors;
                owner.m_allowUnresolvedContributions = m_allowUnresolvedContributions;
                owner.m_revision = m_revision;
                Complete();
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Core.Events;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;

namespace Inno.Editor.Settings;

/// <summary>
/// Owns the discovered Settings catalog and the project-root Settings document.
/// </summary>
[EditorModule("editor-settings", order: int.MinValue)]
public sealed partial class EditorSettings : EditorModule
{
    private readonly EditorSettingsHistory m_editorSettingsHistory = new();
    private readonly EditorSettingsPathUtility m_editorSettingsPathUtility = new();
    private readonly EventDispatcher m_events;
    private readonly EditorSettingsCatalog m_catalog;
    private readonly IEditorHistory m_history;
    private readonly Logger m_log;
    private readonly object m_sync = new();
    private readonly EditorSettingsStore m_store;
    private Dictionary<string, EditorSetting> m_project = new(StringComparer.Ordinal);
    private long m_projectRevision;

    /// <summary>
    /// Creates the Settings service for one project and its shared editor history.
    /// </summary>
    /// <param name="context">
    /// The context that supplies the project root.
    /// </param>
    /// <param name="interactions">
    /// The runtime that owns the shared Undo and Redo history.
    /// </param>
    /// <param name="types">
    /// The host-owned type catalog used to discover setting presentations.
    /// </param>
    /// <param name="logs">
    /// The host-owned logging router used for observer-failure diagnostics.
    /// </param>
    /// <param name="serialization">
    /// The host-owned current-generation serialization registry used for the project document.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name = "context"/> or <paramref name="interactions"/> is
    /// <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the project-root Settings document is malformed.
    /// </exception>
    internal EditorSettings(
        EditorContext context,
        IEditorInteractionHost interactions,
        TypeCatalog types,
        LogRouter logs,
        SerializationRegistry serialization
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(logs);
        ArgumentNullException.ThrowIfNull(serialization);
        m_catalog = new EditorSettingsCatalog(types);
        m_store = new EditorSettingsStore(context.projectDirectory, serialization);
        m_history = interactions.history;
        m_events = interactions.events;
        m_log = logs.CreateLogger<EditorSettings>();
    }

    /// <summary>
    /// Gets the current discovered type-catalog revision.
    /// </summary>
    public long catalogRevision => m_catalog.snapshot.revision + m_projectRevision;

    /// <summary>
    /// Gets all discovered path definitions in deterministic path order.
    /// </summary>
    public IReadOnlyList<EditorSetting> definitions
        => m_catalog.snapshot.definitions
            .Concat(m_project.Values)
            .OrderBy(item => item.path, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Observes committed Apply, Undo and Redo changes through an owned Core Event hub.
    /// </summary>
    /// <param name="observer">
    /// Synchronous callback reading the current committed settings; observer failures are logged and isolated.
    /// </param>
    /// <returns>
    /// A subscription owner that must be disposed before its feature or extension generation retires.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The observer is null.
    /// </exception>
    public IDisposable ListenChanges(Action<EditorSettings> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        EventHub hub = m_events.CreateHub();
        hub.Listen<EditorSettingsChangedEvent>(change =>
        {
            if (!ReferenceEquals(change.settings, this))
            {
                return;
            }
            try
            {
                observer(this);
            }
            catch (Exception exception)
            {
                m_log.Write(LogLevel.Error, "Editor Settings changed subscriber failed: {0}", [exception]);
            }
        });
        return hub;
    }

    /// <summary>
    /// Reads an isolated effective object from one complete Settings path.
    /// </summary>
    /// <param name="path">
    /// The slash-delimited Settings field path.
    /// </param>
    /// <returns>
    /// The stored object, or an isolated copy of the field's default object.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="path"/> is invalid, missing, or describes a page.
    /// </exception>
    public EditorSettingObject Get(string path)
    {
        EditorSetting definition = ResolveField(path);
        lock (m_sync)
        {
            return m_store.TryGet(definition.path, out EditorSettingObject? value) && value is not null
                   ? value
                   : definition.CreateDefault();
        }
    }

    /// <summary>
    /// Releases resources retained by this feature after it has stopped.
    /// </summary>
    protected override void OnDispose() => m_catalog.Dispose();

    internal void RestoreFromHistory(ReadOnlySpan<byte> document)
    {
        lock (m_sync)
        {
            m_store.ReplaceDocument(document);
            revision = Guid.NewGuid();
        }
    }

    internal byte[] CaptureDocument()
    {
        lock (m_sync)
        {
            return m_store.GetDocument();
        }
    }

    internal void ValidateDocument(ReadOnlySpan<byte> document)
    {
        lock (m_sync)
        {
            m_store.ValidateDocument(document);
        }
    }

    internal void NotifyChanged() => m_events.Emit(new EditorSettingsChangedEvent(this));

    /// <summary>
    /// Atomically applies staged field objects as one shared Undo and Redo history entry.
    /// </summary>
    /// <param name="values">
    /// The complete or partial path-addressed objects to apply from the active catalog.
    /// </param>
    /// <param name="resets">
    /// Optional paths whose persisted overrides are removed during the same Apply.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the persisted document changed and one history entry was recorded.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="values"/> is <see langword="null"/> or contains a null object.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when a supplied path is invalid, absent, or describes a page.
    /// </exception>
    /// <exception cref="IOException">
    /// Thrown when the project-root document or its history payload cannot be written.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Thrown when the project-root document is inaccessible.
    /// </exception>
    private bool ApplyValues(
        IReadOnlyDictionary<string, EditorSettingObject> values,
        IReadOnlySet<string>? resets = null
    ) {
        ArgumentNullException.ThrowIfNull(values);
        var normalizedValues = new Dictionary<string, EditorSettingObject>(values.Count, StringComparer.Ordinal);
        foreach ((string path, EditorSettingObject value)in values)
        {
            ArgumentNullException.ThrowIfNull(value);
            EditorSetting definition = ResolveField(path);
            normalizedValues.Add(definition.path, value.Copy());
        }

        HashSet<string>? normalizedResets = null;
        if (resets is not null)
        {
            normalizedResets = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in resets)
            {
                _ = normalizedResets.Add(ResolveField(path).path);
            }
        }

        byte[] before;
        byte[] after;
        lock (m_sync)
        {
            Dictionary<string, EditorSettingObject> replacement = m_store.GetSnapshot();
            bool storageChanged = false;
            if (normalizedResets is not null)
            {
                foreach (string path in normalizedResets)
                {
                    storageChanged |= replacement.Remove(path);
                }
            }

            foreach ((string path, EditorSettingObject candidate)in normalizedValues)
            {
                if (normalizedResets?.Contains(path) == true)
                {
                    continue;
                }
                if (replacement.TryGetValue(path, out EditorSettingObject? current) && current.ValueEquals(candidate))
                {
                    continue;
                }

                if (!replacement.ContainsKey(path) && ResolveField(path).CreateDefault().ValueEquals(candidate))
                {
                    continue;
                }

                replacement[path] = candidate.Copy();
                storageChanged = true;
            }

            if (!storageChanged)
            {
                return false;
            }
            before = m_store.GetDocument();
            m_store.Replace(replacement);
            after = m_store.GetDocument();
        }

        try
        {
            using EditorHistoryChange change = m_editorSettingsHistory.CreateChange(before, after);
            m_history.RecordApplied("Apply Settings", change);
        }
        catch
        {
            lock (m_sync)
            {
                m_store.ReplaceDocument(before);
            }
            throw;
        }

        revision = Guid.NewGuid();
        NotifyChanged();
        return true;
    }

    private EditorSetting ResolveField(string path)
    {
        string normalized = m_editorSettingsPathUtility.Normalize(path);
        if (!m_catalog.snapshot.byPath.TryGetValue(normalized, out EditorSetting? setting)
            && !m_project.TryGetValue(normalized, out setting)
        ) {
            throw new ArgumentException($"No editor setting is registered at '{normalized}'.", nameof(path));
        }
        if (!setting.hasValue)
        {
            throw new ArgumentException($"Editor setting '{normalized}' describes a page.", nameof(path));
        }
        return setting;
    }
}

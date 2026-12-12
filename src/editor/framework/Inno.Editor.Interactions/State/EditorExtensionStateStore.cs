using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Inno.Core.Execution;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

internal sealed class EditorExtensionStateStore
{
    private const double SAVE_INTERVAL_SECONDS = 2.0;
    private const string MODULE_SECTION_PREFIX = "Module.";
    private const string PANEL_SECTION_PREFIX = "Panel.";
    private const string PANELS_SECTION = "Panels";
    private const string PROPERTY_PREFIX = "@inno.property.";

    private readonly EditorContext m_context;
    private readonly EditorExtensionStateDiagnosticPublisher m_diagnostics = new();
    private readonly Logger m_log;
    private readonly SerializationRegistry? m_serialization;
    private readonly SerializationContext? m_serializationContext;
    private readonly ConditionalWeakTable<object, RestoredOwner> m_restoredOwners = new();
    private double m_nextSaveTime;
    private bool m_isShutdownPrepared;

    internal EditorExtensionStateStore(
        EditorContext context,
        Logger log,
        SerializationRegistry? serialization,
        SerializationContext? serializationContext
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(log);
        m_context = context;
        m_log = log;
        m_serialization = serialization;
        m_serializationContext = serializationContext;
    }

    internal bool TryGetPanelOpen(
        string panelID,
        out bool isOpen
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(panelID);
        if (m_context.TryGetLayoutSection(PANELS_SECTION, out IReadOnlyDictionary<string, string> values)
            && values.TryGetValue(panelID, out string? stored)
            && bool.TryParse(stored, out isOpen)
        ) {
            return true;
        }
        isOpen = false;
        return false;
    }

    internal void Capture(
        IReadOnlyList<EditorExtensionCatalog.StateRegistration> registrations,
        IReadOnlyList<EditorExtensionCatalog.PanelRegistration> panels
    ) {
        List<(string message, Exception exception)> failures = [];
        for (int i = 0; i < registrations.Count; i++)
        {
            EditorExtensionCatalog.StateRegistration registration = registrations[i];
            if (!m_restoredOwners.TryGetValue(registration.owner, out RestoredOwner? owner)
                || !owner.isRestored
            ) {
                continue;
            }
            try
            {
                CaptureOwner(registration);
            }
            catch (Exception exception)
            {
                failures.Add(
                    (
                        $"Extension '{registration.id}' failed to capture state: {exception.Message}",
                        exception)
                );
            }
        }
        if (m_diagnostics.PublishCapture(failures.Select(static failure => failure.message).ToArray()))
        {
            for (int i = 0; i < failures.Count; i++)
            {
                m_log.Write(LogLevel.Error, "{0} Full exception: {1}", [failures[i].message, failures[i].exception]);
            }
        }

        // Script panels may register after the first startup save.
        _ = m_context.TryGetLayoutSection(PANELS_SECTION, out IReadOnlyDictionary<string, string> storedPanels);
        var panelValues = new Dictionary<string, string>(storedPanels, StringComparer.Ordinal);
        for (int i = 0; i < panels.Count; i++)
        {
            panelValues[panels[i].attribute.id] = panels[i].panel.isOpen ? "true" : "false";
        }
        m_context.SetLayoutSection(PANELS_SECTION, panelValues);
    }

    internal void RestoreModuleProperties(
        string id,
        EditorModule module
    ) {
        if (m_serialization is null
            || !m_context.TryGetLayoutSection(MODULE_SECTION_PREFIX + id, out IReadOnlyDictionary<string, string> values)
        ) {
            return;
        }
        RestoredOwner owner = m_restoredOwners.GetValue(module, static _ => new RestoredOwner());
        owner.isRestoring = true;
        try
        {
            foreach (SerializationMemberMetadata member in m_serialization.GetMetadata(module.GetType()).members)
            {
                if ((member.visibility & PropertyVisibility.Deserialize) != 0
                    && values.TryGetValue(PROPERTY_PREFIX + member.name, out string? data)
                ) {
                    SerializationPropertyRestoreResult result = m_serialization.RestorePropertiesData(
                        module,
                        Convert.FromBase64String(data),
                        context: m_serializationContext
                    );
                    owner.hasRestoredProperties |= result.restoredCount > 0;
                }
            }
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            owner.automaticRestoreFailure = exception;
        }
        finally
        {
            owner.isRestoring = false;
        }
    }

    internal void Restore(IReadOnlyList<EditorExtensionCatalog.StateRegistration> registrations)
    {
        List<(string message, Exception exception)> failures = [];
        for (int i = 0; i < registrations.Count; i++)
        {
            EditorExtensionCatalog.StateRegistration registration = registrations[i];
            RestoredOwner owner = m_restoredOwners.GetValue(registration.owner, static _ => new RestoredOwner());
            if (owner.isRestored || owner.isRestoring)
            {
                continue;
            }
            owner.isRestoring = true;
            try
            {
                registration.restore?.Invoke(CreateState(registration));
                if (owner.automaticRestoreFailure is Exception failure)
                {
                    failures.Add(($"Extension '{registration.id}' failed to restore properties: {failure.Message}", failure));
                    continue;
                }
                if (owner.hasRestoredProperties && registration.owner is EditorModule module)
                {
                    module.ConfigurationChanged(m_context);
                }
                owner.isRestored = true;
            }
            catch (Exception exception)
            {
                failures.Add(
                    (
                        $"Extension '{registration.id}' failed to restore state: {exception.Message}",
                        exception)
                );
            }
            finally
            {
                owner.isRestoring = false;
            }
        }
        if (m_diagnostics.PublishRestore(failures.Select(static failure => failure.message).ToArray()))
        {
            for (int i = 0; i < failures.Count; i++)
            {
                m_log.Write(LogLevel.Error, "{0} Full exception: {1}", [failures[i].message, failures[i].exception]);
            }
        }
        SaveIfChanged();
    }

    internal void ClearDiagnostics() => m_diagnostics.Dispose();

    internal void Update(
        double elapsedSeconds,
        IReadOnlyList<EditorExtensionCatalog.StateRegistration> registrations,
        IReadOnlyList<EditorExtensionCatalog.PanelRegistration> panels
    ) {
        if (m_isShutdownPrepared || elapsedSeconds < m_nextSaveTime)
        {
            return;
        }
        m_nextSaveTime = elapsedSeconds + SAVE_INTERVAL_SECONDS;
        Capture(registrations, panels);
        SaveIfChanged();
    }

    internal void Save(
        IReadOnlyList<EditorExtensionCatalog.StateRegistration> registrations,
        IReadOnlyList<EditorExtensionCatalog.PanelRegistration> panels
    ) {
        if (m_isShutdownPrepared)
        {
            SaveIfChanged();
            return;
        }
        Capture(registrations, panels);
        SaveIfChanged();
    }

    internal void PrepareShutdown(
        IReadOnlyList<EditorExtensionCatalog.StateRegistration> registrations,
        IReadOnlyList<EditorExtensionCatalog.PanelRegistration> panels
    ) {
        if (m_isShutdownPrepared)
        {
            return;
        }

        // Freeze periodic persistence before capturing the terminal extension snapshot. Module
        // shutdown may unload scenes and clear panels, and that transient teardown state must
        // never replace the state the user had immediately before closing the editor.
        m_isShutdownPrepared = true;
        Capture(registrations, panels);
        SaveIfChanged();
    }

    private EditorState CreateState(EditorExtensionCatalog.StateRegistration registration)
    {
        string sectionName = GetSectionName(registration);
        if (!m_context.TryGetLayoutSection(sectionName, out IReadOnlyDictionary<string, string> values))
        {
            return new EditorJsonState(values: null);
        }
        return new EditorJsonState(values);
    }

    private void CaptureOwner(EditorExtensionCatalog.StateRegistration registration)
    {
        var state = new EditorJsonState();
        registration.capture?.Invoke(state);
        string section = GetSectionName(registration);
        if (registration.owner is not EditorModule module)
        {
            m_context.SetLayoutSection(section, state.Export());
            return;
        }

        var values = new Dictionary<string, string>(state.Export(), StringComparer.Ordinal);
        if (m_context.TryGetLayoutSection(section, out IReadOnlyDictionary<string, string> previous))
        {
            foreach ((string key, string value) in previous)
            {
                bool automatic = key.StartsWith(PROPERTY_PREFIX, StringComparison.Ordinal);
                if (automatic ? m_serialization is null : registration.capture is null)
                {
                    values.TryAdd(key, value);
                }
            }
        }
        if (m_serialization is not null)
        {
            IReadOnlyList<SerializationPropertySnapshot> snapshots = m_serialization.CaptureProperties(
                module,
                m_serializationContext
            );
            foreach (SerializationPropertySnapshot snapshot in snapshots)
            {
                values.Add(
                    PROPERTY_PREFIX + snapshot.name,
                    Convert.ToBase64String(m_serialization.EncodePropertySnapshots([snapshot]))
                );
            }
        }
        if (values.Count == 0)
        {
            _ = m_context.RemoveLayoutSection(section);
            return;
        }
        m_context.SetLayoutSection(section, values);
    }

    private void SaveIfChanged()
    {
        try
        {
            _ = m_context.SaveLayoutIfChanged();
            m_diagnostics.ResolveSave();
        }
        catch (Exception exception)
        {
            if (m_diagnostics.PublishSave(exception))
            {
                m_log.Write(
                    LogLevel.Error,
                    "Editor extension state could not be saved to '{0}': {1}",
                    [m_context.layoutPath, exception]
                );
            }
        }
    }

    private static string GetSectionName(EditorExtensionCatalog.StateRegistration registration)
    {
        string prefix = registration.kind switch
        {
            EditorExtensionCatalog.StateOwnerKind.Module => MODULE_SECTION_PREFIX,
            EditorExtensionCatalog.StateOwnerKind.Panel => PANEL_SECTION_PREFIX,
            _ => throw new ArgumentOutOfRangeException(nameof(registration))
        };
        return prefix + registration.id;
    }

    private sealed class RestoredOwner
    {
        internal Exception? automaticRestoreFailure;
        internal bool hasRestoredProperties;
        internal bool isRestoring;
        internal bool isRestored;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Build;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Exporting;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;

namespace Inno.Editor.Panel.Settings;

internal sealed class SettingsEditSession : IDisposable
{
    private readonly EditorSettings m_editorSettings;
    private readonly ProjectSettingsEditor m_projectSettings;
    private readonly HashSet<string> m_editorInitiallyNonDefault = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_editorModified = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_editorResetIntent = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_editorResets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EditorSettingObject> m_editorValues = new(StringComparer.Ordinal);
    private readonly HashSet<ProjectSettingID> m_projectModified = [];
    private readonly HashSet<ProjectSettingID> m_projectInitiallyNonDefault = [];
    private readonly HashSet<ProjectSettingID> m_projectResetIntent = [];
    private readonly HashSet<ProjectSettingID> m_projectResets = [];
    private readonly Dictionary<ProjectSettingID, ISerializable> m_projectOriginalValues = [];
    private readonly Dictionary<ProjectSettingID, ISerializable> m_projectValues = [];
    private readonly BuildSettingsEdits m_buildSettings;
    private readonly BuildPipeline m_buildPipeline;
    private readonly IEditorHistory m_history;
    private readonly EditorInteractions m_interactions;
    private readonly Guid m_projectOwnerID;
    private Guid m_editorRevision;
    private long m_projectRevision;
    private BuildSettings m_buildDefault;
    private BuildSettings m_buildOriginal;
    private BuildSettings m_buildValue;
    private EditorActionClient? m_applyClient;
    private Guid m_applyOperation;
    private byte[] m_buildBaseline;

    internal SettingsEditSession(
        EditorSettings editorSettings,
        ProjectSettingsEditor projectSettings,
        BuildPipeline buildPipeline,
        BuildSettingsEdits buildSettings,
        EditorInteractions interactions
    ) {
        ArgumentNullException.ThrowIfNull(editorSettings);
        ArgumentNullException.ThrowIfNull(projectSettings);
        ArgumentNullException.ThrowIfNull(buildPipeline);
        ArgumentNullException.ThrowIfNull(buildSettings);
        ArgumentNullException.ThrowIfNull(interactions);
        m_editorSettings = editorSettings;
        m_projectSettings = projectSettings;
        m_buildPipeline = buildPipeline;
        m_buildSettings = buildSettings;
        m_interactions = interactions;
        m_history = interactions.history;
        m_editorRevision = editorSettings.revision;
        m_projectOwnerID = projectSettings.ownerID;
        m_projectRevision = projectSettings.revision;
        this.editorCatalogRevision = editorSettings.catalogRevision;
        this.projectCatalogRevision = projectSettings.catalogRevision;
        m_buildDefault = buildSettings.defaultSettings;
        BuildSettingsEdit capturedBuild = buildSettings.Capture();
        m_buildOriginal = capturedBuild.value;
        m_buildBaseline = capturedBuild.expectedDocument;
        m_buildValue = m_buildOriginal.Copy();

        List<SettingsField> fields = [];
        foreach (EditorSetting definition in editorSettings.definitions)
        {
            if (!definition.hasValue)
            {
                continue;
            }
            fields.Add(new SettingsField(definition));
            EditorSettingObject value = editorSettings.Get(definition.path);
            m_editorValues.Add(definition.path, value);
            if (!definition.IsDefault(value))
            {
                m_editorInitiallyNonDefault.Add(definition.path);
            }
        }
        foreach (ProjectSettingEditor definition in projectSettings.definitions)
        {
            fields.Add(new SettingsField(definition));
            if (m_projectValues.ContainsKey(definition.settingID))
            {
                continue;
            }
            ISerializable value = projectSettings.Get(definition);
            m_projectValues.Add(definition.settingID, value);
            m_projectOriginalValues.Add(definition.settingID, projectSettings.Get(definition));
            if (!definition.ValuesEqual(value, projectSettings.GetComposedDefault(definition)))
            {
                m_projectInitiallyNonDefault.Add(definition.settingID);
            }
        }
        foreach (BuildSettingsField definition in BuildSettingsPresentation.fields)
        {
            fields.Add(new SettingsField(definition));
        }

        string? duplicatePath = fields
            .GroupBy(static field => field.path, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1)?.Key;
        if (duplicatePath is not null)
        {
            throw new InvalidOperationException($"Settings field path '{duplicatePath}' is registered more than once.");
        }

        this.definitions = fields
            .OrderBy(static field => field.path, StringComparer.Ordinal)
            .ThenBy(static field => field.order)
            .ToArray();
        this.pages = BuildPages(editorSettings.definitions, definitions);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_applyClient?.Dispose();
        m_applyClient = null;
        m_applyOperation = Guid.Empty;
    }

    internal long editorCatalogRevision { get; }
    internal long projectCatalogRevision { get; }
    internal IReadOnlyList<SettingsField> definitions { get; }
    internal IReadOnlyList<SettingsPage> pages { get; }
    internal bool isEditorDirty => m_editorModified.Count > 0 || m_editorResets.Count > 0;
    internal bool isProjectDirty => m_projectModified.Count > 0 || m_projectResets.Count > 0;
    internal bool isBuildDirty => !BuildSettingsField.ValuesEqual(m_buildValue, m_buildOriginal);
    internal bool canApply => m_applyClient is null && !m_history.isFaulted;
    internal bool isHistoryFaulted => m_history.isFaulted;
    internal bool isDirty => isEditorDirty || isProjectDirty || isBuildDirty;

    internal bool Draw(SettingsField field)
    {
        if (field.editor is EditorSetting editor)
        {
            return editor.Draw(m_editorValues[editor.path]);
        }
        if (field.project is ProjectSettingEditor project)
        {
            return project.Draw(m_projectValues[project.settingID]);
        }
        if (field.build is BuildSettingsField build)
        {
            return build.Draw(m_buildValue, m_buildPipeline);
        }
        throw new InvalidOperationException($"Settings field '{field.path}' has no owner.");
    }

    internal bool CanReset(SettingsField field)
    {
        if (field.editor is EditorSetting editor)
        {
            return !editor.IsDefault(m_editorValues[editor.path]);
        }
        if (field.build is BuildSettingsField build)
        {
            return !build.IsDefault(m_buildValue, m_buildDefault);
        }
        ProjectSettingEditor project = field.project
                                       ?? throw new InvalidOperationException($"Settings field '{field.path}' has no owner.");
        bool differsFromDefault = !project.ValuesEqual(
            m_projectValues[project.settingID],
            m_projectSettings.GetComposedDefault(project)
        );
        return differsFromDefault;
    }

    internal bool CanReset(SettingsPage page)
    {
        for (int i = 0; i < page.settings.Count; i++)
        {
            if (CanReset(page.settings[i]))
            {
                return true;
            }
        }
        for (int i = 0; i < page.children.Count; i++)
        {
            if (CanReset(page.children[i]))
            {
                return true;
            }
        }
        return false;
    }

    internal void Reset(SettingsField field)
    {
        if (!CanReset(field))
        {
            return;
        }
        if (field.editor is EditorSetting editor)
        {
            m_editorValues[editor.path] = editor.defaultValue;
            SetResetState(
                editor.path,
                m_editorInitiallyNonDefault.Contains(editor.path),
                m_editorResetIntent,
                m_editorResets
            );
            _ = m_editorModified.Remove(editor.path);
            return;
        }
        if (field.build is BuildSettingsField build)
        {
            build.Reset(m_buildValue, m_buildDefault);
            return;
        }
        ProjectSettingEditor project = field.project
                                       ?? throw new InvalidOperationException($"Settings field '{field.path}' has no owner.");
        m_projectValues[project.settingID] = m_projectSettings.GetComposedDefault(project);
        SetResetState(
            project.settingID,
            m_projectInitiallyNonDefault.Contains(project.settingID),
            m_projectResetIntent,
            m_projectResets
        );
        _ = m_projectModified.Remove(project.settingID);
    }

    internal void Reset(SettingsPage page)
    {
        for (int i = 0; i < page.settings.Count; i++)
        {
            Reset(page.settings[i]);
        }
        for (int i = 0; i < page.children.Count; i++)
        {
            Reset(page.children[i]);
        }
    }

    internal void UpdateDirty(
        SettingsField field,
        bool differsFromDrawBaseline
    ) {
        if (field.build is not null)
        {
            return;
        }
        if (field.editor is EditorSetting editor)
        {
            UpdateDirty(editor.path, differsFromDrawBaseline, m_editorModified, m_editorResets, m_editorResetIntent);
            return;
        }
        ProjectSettingID id = field.project?.settingID
                              ?? throw new InvalidOperationException($"Settings field '{field.path}' has no owner.");
        ProjectSettingEditor project = field.project;
        ISerializable value = m_projectValues[id];
        if (m_projectResetIntent.Contains(id))
        {
            ISerializable composedDefault = m_projectSettings.GetComposedDefault(project);
            if (project.ValuesEqual(value, composedDefault))
            {
                _ = m_projectModified.Remove(id);
                return;
            }
            _ = m_projectResetIntent.Remove(id);
            _ = m_projectResets.Remove(id);
        }

        bool differsFromOriginal = !project.ValuesEqual(value, m_projectOriginalValues[id]);
        if (differsFromOriginal)
        {
            _ = m_projectModified.Add(id);
        }
        else
        {
            _ = m_projectModified.Remove(id);
        }
    }

    internal bool Apply()
    {
        if (!canApply)
        {
            throw new InvalidOperationException(
                "Settings cannot be applied while their previous transaction or History requires recovery."
            );
        }
        bool editorDirty = isEditorDirty;
        bool projectDirty = isProjectDirty;
        bool buildDirty = isBuildDirty;
        bool changed = false;
        bool editorApplied = false;
        bool projectApplied = false;
        bool buildApplied = false;
        m_applyClient = m_interactions.CreateClient();
        try
        {
            EditorActionResult started = m_applyClient.BeginEdit("Apply Settings");
            RequireSuccess(started);
            m_applyOperation = started.operationID;
            if (editorDirty)
            {
                changed |= ApplyEditor();
                editorApplied = true;
            }
            if (projectDirty)
            {
                changed |= ApplyProject();
                projectApplied = true;
            }
            if (buildDirty)
            {
                changed |= ApplyBuild();
                buildApplied = true;
            }
            RequireSuccess(m_applyClient.Commit(m_applyOperation));
            Dispose();
        }
        catch (Exception failure)
        {
            try
            {
                Dispose();
                if (editorApplied)
                {
                    m_editorRevision = m_editorSettings.revision;
                }
                if (projectApplied)
                {
                    m_projectRevision = m_projectSettings.revision;
                }
                if (buildApplied)
                {
                    m_buildBaseline = m_buildSettings.Capture().expectedDocument;
                }
            }
            catch (Exception rollbackFailure)
            {
                throw new AggregateException(
                    "Settings Apply failed and its History transaction could not retire. Recovery is required before further editing.",
                    failure,
                    rollbackFailure
                );
            }
            throw;
        }
        if (editorDirty)
        {
            AcceptEditorValues();
        }
        if (projectDirty)
        {
            AcceptProjectValues();
        }
        if (buildDirty)
        {
            AcceptBuildValues();
        }
        return changed;
    }

    private bool ApplyEditor()
    {
        Dictionary<string, EditorSettingObject> values = m_editorModified.ToDictionary(
            path => path,
            path => m_editorValues[path],
            StringComparer.Ordinal
        );
        var edit = new EditorSettingsEdit
        {
            revision = m_editorRevision,
            catalogRevision = editorCatalogRevision,
            values = values,
            resets = m_editorResets.ToArray()
        };
        EditorActionResult result = ApplyAction(SettingsActionIDs.C_APPLY_EDITOR, edit);
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
        return result.values["changed"] == "true";
    }

    private void AcceptEditorValues()
    {
        m_editorRevision = m_editorSettings.revision;
        m_editorModified.Clear();
        m_editorInitiallyNonDefault.Clear();
        m_editorResetIntent.Clear();
        m_editorResets.Clear();
        foreach (SettingsField field in definitions.Where(static field => field.scope == SettingsScope.Editor))
        {
            EditorSetting definition = field.editor!;
            EditorSettingObject value = m_editorSettings.Get(field.path);
            m_editorValues[field.path] = value;
            if (!definition.IsDefault(value))
            {
                m_editorInitiallyNonDefault.Add(field.path);
            }
        }
    }

    private bool ApplyProject()
    {
        Dictionary<ProjectSettingID, ISerializable> values = m_projectModified.ToDictionary(id => id, id => m_projectValues[id]);
        ProjectSettingsEdit edit = m_projectSettings.CaptureEdit(values, m_projectResets, m_projectOwnerID, m_projectRevision);
        EditorActionResult result = ApplyAction(SettingsActionIDs.C_APPLY_PROJECT, edit);
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
        return result.values["changed"] == "true";
    }

    private void AcceptProjectValues()
    {
        m_projectRevision = m_projectSettings.revision;
        m_projectModified.Clear();
        m_projectInitiallyNonDefault.Clear();
        m_projectResetIntent.Clear();
        m_projectResets.Clear();
        foreach (SettingsField field in definitions
            .Where(static field => field.scope == SettingsScope.Project)
            .GroupBy(static field => field.project!.settingID)
            .Select(static group => group.First())
        ) {
            ProjectSettingEditor definition = field.project!;
            ISerializable value = m_projectSettings.Get(definition);
            m_projectValues[definition.settingID] = value;
            m_projectOriginalValues[definition.settingID] = m_projectSettings.Get(definition);
            if (!definition.ValuesEqual(value, m_projectSettings.GetComposedDefault(definition)))
            {
                m_projectInitiallyNonDefault.Add(definition.settingID);
            }
        }
    }

    private bool ApplyBuild()
    {
        var edit = new BuildSettingsEdit { expectedDocument = m_buildBaseline, value = m_buildValue };
        EditorActionResult result = ApplyAction(BuildSettingsActionIDs.C_APPLY, edit);
        return result.values["changed"] == "true";
    }

    private EditorActionResult ApplyAction(
        string id,
        ISerializable argument
    ) {
        EditorActionResult result = m_applyClient!.Update(m_applyOperation, m_interactions.CreateRequest(id, argument));
        RequireSuccess(result);
        return result;
    }

    private void AcceptBuildValues()
    {
        m_buildBaseline = m_buildSettings.Capture().expectedDocument;
        m_buildDefault = m_buildSettings.defaultSettings;
        m_buildOriginal = m_buildValue.Copy();
        m_buildValue = m_buildOriginal.Copy();
    }

    private static void RequireSuccess(EditorActionResult result)
    {
        if (!result.succeeded && result.status != EditorActionStatus.Running)
        {
            throw new InvalidOperationException(result.message);
        }
    }

    private static void UpdateDirty<T>(
        T id,
        bool differs,
        ISet<T> modified,
        ISet<T> resets,
        ISet<T> resetIntent
    ) where T : notnull
    {
        if (differs)
        {
            _ = modified.Add(id);
            _ = resets.Remove(id);
            return;
        }
        _ = modified.Remove(id);
        if (resetIntent.Contains(id))
        {
            _ = resets.Add(id);
        }
    }

    private static void SetResetState<T>(
        T id,
        bool changesEffectiveValue,
        ISet<T> resetIntent,
        ISet<T> resets
    ) where T : notnull
    {
        if (changesEffectiveValue)
        {
            _ = resetIntent.Add(id);
            _ = resets.Add(id);
            return;
        }
        _ = resetIntent.Remove(id);
        _ = resets.Remove(id);
    }

    private static SettingsPage[] BuildPages(
        IReadOnlyList<EditorSetting> editorDefinitions,
        IReadOnlyList<SettingsField> fields
    ) {
        var root = new MutablePage(string.Empty, string.Empty);
        var byPath = new Dictionary<string, MutablePage>(StringComparer.Ordinal)
        {
            [string.Empty] = root
        };

        foreach (EditorSetting definition in editorDefinitions.Where(static definition => !definition.hasValue))
        {
            MutablePage page = EnsurePage(definition.path, byPath);
            page.description = definition.description;
        }
        foreach (SettingsField field in fields)
        {
            EnsurePage(field.pagePath, byPath).settings.Add(field);
        }

        string? collision = fields.Select(static field => field.path).FirstOrDefault(byPath.ContainsKey);
        if (collision is not null)
        {
            throw new InvalidOperationException($"Settings path '{collision}' cannot be a field and a page.");
        }

        return root.children
            .OrderBy(static page => page.label, StringComparer.OrdinalIgnoreCase)
            .Select(static page => page.Build())
            .ToArray();
    }

    private static MutablePage EnsurePage(
        string path,
        IDictionary<string, MutablePage> byPath
    ) {
        if (byPath.TryGetValue(path, out MutablePage? existing))
        {
            return existing;
        }
        string[] segments = path.Split('/');
        string currentPath = string.Empty;
        MutablePage parent = byPath[string.Empty];
        for (int i = 0; i < segments.Length; i++)
        {
            currentPath = currentPath.Length == 0 ? segments[i] : $"{currentPath}/{segments[i]}";
            if (byPath.TryGetValue(currentPath, out MutablePage? current))
            {
                parent = current;
                continue;
            }
            current = new MutablePage(currentPath, segments[i]);
            byPath.Add(currentPath, current);
            parent.children.Add(current);
            parent = current;
        }
        return parent;
    }

    private sealed class MutablePage(
        string path,
        string label
    ) {
        internal readonly List<MutablePage> children = [];
        internal readonly List<SettingsField> settings = [];
        internal string? description;
        internal string label { get; } = label;

        internal SettingsPage Build()
        {
            SettingsField[] orderedSettings = settings
                .OrderBy(static setting => setting.section, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static setting => setting.order)
                .ThenBy(static setting => setting.label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static setting => setting.path, StringComparer.Ordinal)
                .ToArray();
            SettingsPage[] orderedChildren = children
                .OrderBy(static page => page.label, StringComparer.OrdinalIgnoreCase)
                .Select(static page => page.Build())
                .ToArray();
            string fallback = path switch
            {
                "Editor" => "Configure Editor-only appearance, tools, and authoring preferences.",
                "Project" => "Configure runtime-facing project behavior and Plugin-provided protocols.",
                "Build" => "Configure project-owned defaults copied into temporary export requests.",
                _ => $"Browse {label} settings and related options."
            };
            return new SettingsPage(
                path,
                label,
                string.IsNullOrWhiteSpace(description) ? fallback : description,
                orderedSettings,
                orderedChildren
            );
        }
    }
}

internal enum SettingsScope
{
    Editor,
    Project,
    Build
}

internal sealed record SettingsPage(
    string path,
    string label,
    string description,
    IReadOnlyList<SettingsField> settings,
    IReadOnlyList<SettingsPage> children
) {
    internal bool hasSettings => settings.Count > 0;
}

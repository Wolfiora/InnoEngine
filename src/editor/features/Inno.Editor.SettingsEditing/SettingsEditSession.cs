using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Build;
using Inno.Build.Managed;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Exporting;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Stages Settings values and applies them in one Editor History transaction.
/// </summary>
public sealed class SettingsEditSession : IDisposable
{
    private readonly BuildSettingsDefinitions m_buildSettingsDefinitions = new();
    private readonly EditorSettings m_editorSettings;
    private readonly ProjectSettingsEditor m_projectSettings;
    private readonly HashSet<string> m_editorInitiallyNonDefault = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_editorModified = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_editorResetIntent = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_editorResets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EditorSettingObject> m_editorValues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EditorSettingObject> m_editorOriginalValues = new(StringComparer.Ordinal);
    private readonly HashSet<ProjectSettingID> m_projectModified = [];
    private readonly HashSet<ProjectSettingID> m_projectInitiallyNonDefault = [];
    private readonly HashSet<ProjectSettingID> m_projectResetIntent = [];
    private readonly HashSet<ProjectSettingID> m_projectResets = [];
    private readonly Dictionary<ProjectSettingID, ISerializable> m_projectOriginalValues = [];
    private readonly Dictionary<ProjectSettingID, ISerializable> m_projectValues = [];
    private readonly BuildSettingsEdits m_buildSettings;
    private readonly BuildPipeline m_buildPipeline;
    private readonly IEditorHistory m_history;
    private readonly IEditorInteractionHost m_interactions;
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
        IEditorInteractionHost interactions
    ) {
        ArgumentNullException.ThrowIfNull(editorSettings);
        ArgumentNullException.ThrowIfNull(projectSettings);
        ArgumentNullException.ThrowIfNull(buildSettings);
        ArgumentNullException.ThrowIfNull(interactions);
        m_editorSettings = editorSettings;
        m_projectSettings = projectSettings;
        m_buildSettings = buildSettings;
        m_buildPipeline = buildPipeline;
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
            m_editorOriginalValues.Add(definition.path, editorSettings.Get(definition.path));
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
        foreach (BuildSettingsField definition in m_buildSettingsDefinitions.fields)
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

    /// <summary>
    /// Gets the pages for the staged settings form.
    /// </summary>
    public IReadOnlyList<SettingsPage> pages { get; }

    /// <summary>
    /// Gets whether shared History can accept a Settings transaction.
    /// </summary>
    public bool canApply => m_applyClient is null && !m_history.isFaulted;

    /// <summary>
    /// Gets whether shared History has lost integrity.
    /// </summary>
    public bool isHistoryFaulted => m_history.isFaulted;

    /// <summary>
    /// Gets whether the staged values differ from their accepted baselines.
    /// </summary>
    public bool isDirty => isEditorDirty || isProjectDirty || isBuildDirty;

    /// <summary>
    /// Gets the staged Build Settings values for the current session.
    /// </summary>
    public BuildSettings buildValue => m_buildValue;

    /// <summary>
    /// Gets the configured targets available for Game export.
    /// </summary>
    public IReadOnlyList<BuildTargetID> availableGameTargets => m_buildPipeline.availableGameTargets;

    /// <inheritdoc/>
    public void Dispose()
    {
        m_applyClient?.Dispose();
        m_applyClient = null;
        m_applyOperation = Guid.Empty;
    }

    /// <summary>
    /// Gets the display label of a Game target.
    /// </summary>
    /// <param name="target">
    /// The target whose label is needed.
    /// </param>
    /// <returns>
    /// The configured label or a label identifying the unavailable target.
    /// </returns>
    public string GetGameTargetLabel(BuildTargetID target)
        => m_buildPipeline.TryGetGameTargetDisplayName(target, out string label) ? label : $"Missing ({target})";

    /// <summary>
    /// Gets the managed deployments compatible with the staged Game target.
    /// </summary>
    /// <returns>
    /// The available managed deployment modes.
    /// </returns>
    public IReadOnlyList<ManagedDeploymentID> GetManagedDeployments()
        => m_buildPipeline.GetManagedDeployments(m_buildValue.gameTarget);

    /// <summary>
    /// Gets the staged object for an Editor field.
    /// </summary>
    /// <param name="definition">
    /// The field definition from this session.
    /// </param>
    /// <returns>
    /// The editable value.
    /// </returns>
    public EditorSettingObject GetValue(EditorSetting definition) => m_editorValues[definition.path];

    /// <summary>
    /// Gets the staged object for a Project field.
    /// </summary>
    /// <param name="definition">
    /// The field definition from this session.
    /// </param>
    /// <returns>
    /// The editable value.
    /// </returns>
    public ISerializable GetValue(ProjectSettingEditor definition) => m_projectValues[definition.settingID];

    /// <summary>
    /// Checks whether the field differs from its composed default.
    /// </summary>
    /// <param name="field">
    /// The field from this session.
    /// </param>
    /// <returns>
    /// Whether the field can be reset.
    /// </returns>
    public bool CanReset(SettingsField field)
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

    /// <summary>
    /// Checks whether a field on this page or its descendants can be reset.
    /// </summary>
    /// <param name="page">
    /// The page from this session.
    /// </param>
    /// <returns>
    /// Whether the page can be reset.
    /// </returns>
    public bool CanReset(SettingsPage page)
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

    /// <summary>
    /// Stages the reset of a field to its composed default.
    /// </summary>
    /// <param name="field">
    /// The field from this session.
    /// </param>
    public void Reset(SettingsField field)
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

    /// <summary>
    /// Stages the reset of a page and its descendants.
    /// </summary>
    /// <param name="page">
    /// The page from this session.
    /// </param>
    public void Reset(SettingsPage page)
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

    /// <summary>
    /// Records a change to a staged field after editing.
    /// </summary>
    /// <param name="field">
    /// The field from this session.
    /// </param>
    public void UpdateDirty(SettingsField field)
    {
        if (field.build is not null)
        {
            return;
        }
        if (field.editor is EditorSetting editor)
        {
            EditorSettingObject staged = m_editorValues[editor.path];
            if (m_editorResetIntent.Contains(editor.path))
            {
                if (editor.IsDefault(staged))
                {
                    _ = m_editorModified.Remove(editor.path);
                    _ = m_editorResets.Add(editor.path);
                    return;
                }
                _ = m_editorResets.Remove(editor.path);
            }
            if (staged.ValueEquals(m_editorOriginalValues[editor.path]))
            {
                _ = m_editorModified.Remove(editor.path);
            }
            else
            {
                _ = m_editorModified.Add(editor.path);
            }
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

    /// <summary>
    /// Applies all staged changes in a single History transaction.
    /// </summary>
    /// <returns>
    /// Whether applying the changes modified the saved settings.
    /// </returns>
    public bool Apply()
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

    internal long editorCatalogRevision { get; }
    internal long projectCatalogRevision { get; }
    internal IReadOnlyList<SettingsField> definitions { get; }

    internal bool isEditorDirty => m_editorModified.Count > 0 || m_editorResets.Count > 0;
    internal bool isProjectDirty => m_projectModified.Count > 0 || m_projectResets.Count > 0;
    internal bool isBuildDirty => !m_buildSettingsDefinitions.ValuesEqual(m_buildValue, m_buildOriginal);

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
        EditorActionResult result = ApplyAction(SettingsActionIDs.APPLY_EDITOR, edit);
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
            m_editorOriginalValues[field.path] = m_editorSettings.Get(field.path);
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
        EditorActionResult result = ApplyAction(SettingsActionIDs.APPLY_PROJECT, edit);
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
        EditorActionResult result = ApplyAction(BuildSettingsActionIDs.APPLY, edit);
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

    private void RequireSuccess(EditorActionResult result)
    {
        if (!result.succeeded && result.status != EditorActionStatus.Running)
        {
            throw new InvalidOperationException(result.message);
        }
    }

    private void SetResetState<T>(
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

    private SettingsPage[] BuildPages(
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

    private MutablePage EnsurePage(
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

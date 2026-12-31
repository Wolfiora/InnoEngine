using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Editor.Settings;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scene.Layers;

using SceneTransform = Inno.Scene.Components.Transform;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector : ScrollViewer
{
    private readonly AssetScopeRules m_assetScopeRules = new();
    private readonly InspectionMetadata m_inspectionMetadata = new();
    private readonly EditorDisplayNames m_editorDisplayNames = new();
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly IEditorInteractionHost m_interactions;
    private readonly AvaloniaContentControls m_contentControls;
    private readonly AvaloniaPanelQuery m_panelQuery;
    private readonly EditorContext m_context;
    private readonly Action<Action> m_enqueue;
    private readonly Func<EditorActionRequest, string?, EditorActionResult> m_execute;
    private readonly Action m_requestRefresh;
    private readonly Func<string?> m_readStatus;
    private readonly Action<string?> m_reportStatus;
    private readonly ContentControl m_inspectorHeader = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };

    private readonly ContentControl m_inspectorHeaderActions = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Right,
        VerticalContentAlignment = VerticalAlignment.Center,
        IsVisible = false
    };

    private readonly StackPanel m_inspectorProperties = new() { Classes = { AvaloniaInspectorControls.LABEL_SCOPE, "inspector-body" } };
    private readonly HashSet<EditorObjectReference> m_collapsedInspectorSections = [];
    private readonly HashSet<(EditorObjectReference target, string property, string title)> m_collapsedPropertyGroups = [];
    private readonly Dictionary<EditorPanelContent, StackPanel> m_propertyDrawers = [];
    private readonly HashSet<EditorObjectReference> m_propertyProjectionTargets = [];
    private readonly Dictionary<EditorObjectReference, StackPanel> m_sectionRows = [];
    private readonly List<(StackPanel rows, SceneObjectSnapshot item)> m_deferredSections = [];
    private readonly Func<DragEventArgs, Guid?> m_resolveAssetDrag;
    private readonly List<(Func<EditorTypeIcons, EditorIcon> resolve, TextBlock label)> m_typeIcons = [];
    private ScenePropertyObservation? m_propertyProjection;
    private (EditorObjectReference reference, bool editable)[] m_inspectorSelection = [];
    private Guid m_inspectorGeneration;
    private SceneObjectSnapshot[] m_inspectorPresentation = [];
    private long m_inspectorSettingsRevision;
    private bool m_inspectorWasVisible;

    internal AvaloniaInspector(
        EditorContext context,
        IEditorInteractionHost interactions,
        AvaloniaPresentationContext presentation,
        Action<Action> enqueue,
        Func<EditorActionRequest, string?, EditorActionResult> execute,
        Action requestRefresh,
        Func<string?> readStatus,
        Action<string?> reportStatus,
        Func<DragEventArgs, Guid?> resolveAssetDrag,
        Action<EditorObjectReference> openSource,
        AvaloniaEditorModules modules
    ) {
        m_modules = modules;
        m_context = context;
        m_interactions = interactions;
        m_contentControls = new AvaloniaContentControls(interactions);
        m_shaderInspector = new AvaloniaShaderInspector(interactions, presentation, enqueue, openSource);
        m_enqueue = enqueue;
        m_execute = execute;
        m_requestRefresh = requestRefresh;
        m_readStatus = readStatus;
        m_reportStatus = reportStatus;
        m_panelQuery = new AvaloniaPanelQuery(interactions, reportStatus);
        m_resolveAssetDrag = resolveAssetDrag;
        // Reserve only the collapsed overlay track while the Inspector can scroll.
        ScrollChanged += (
            _,
            _
        ) => m_inspectorProperties.Classes.Set("scrollable", Extent.Height > Viewport.Height);
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Content = m_inspectorProperties;
        this.panel = CreatePanel();
        ShowEmptyInspector();
    }

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    internal Dictionary<string, string[]> collectionOrders { get; set; } = new(StringComparer.Ordinal);

    internal bool isEditing => m_inspectorGesture?.isActive == true;

    internal event Action<bool>? keyboardCaptureChanged;

    internal void RefreshIcons(EditorTypeIcons icons)
    {
        foreach ((Func<EditorTypeIcons, EditorIcon> resolve, TextBlock label) in m_typeIcons)
        {
            EditorIcon.SetGlyph(label, resolve(icons));
        }
    }

    internal void RefreshSelection(
        bool refreshLockedSelection,
        bool projectionOnly = false
    ) {
        object? selected = m_interactions.selection.selectedTarget;
        if (!ReferenceEquals(selected, m_activeShaderSelection))
        {
            m_activeShaderSelection = null;
        }
        int count = m_interactions.selection.count;
        _ = m_interactions.TryGetModule(out SceneQueries? queries);
        SceneObjectSnapshot[] sceneSelection;
        if (m_selectionLock.target is { } locked)
        {
            if (!refreshLockedSelection)
            {
                return;
            }
            (selected, count, sceneSelection) = ResolveLockedSelection(locked, reference => queries?.FindHierarchyTarget(reference));
        }
        else
        {
            sceneSelection = ResolveSceneSelection(queries, m_interactions.GetSelection().references);
        }
        if (projectionOnly && sceneSelection.Length == 0 && m_inspectorSelection.Length == 0)
        {
            // Content that presents no scene element is independent of a Play hierarchy publication.
            return;
        }
        RefreshLockButton(selected, sceneSelection);
        bool restoreLockFocus = m_lockButton.IsFocused;
        NavigationMethod lockNavigation = m_lockButton.Classes.Contains(":focus-visible")
                                          ? NavigationMethod.Tab
                                          : NavigationMethod.Unspecified;
        RefreshInspectorContent(selected, count, sceneSelection, projectionOnly);
        if (restoreLockFocus && !m_lockButton.IsFocused)
        {
            m_lockButton.Focus(lockNavigation);
        }
    }

    internal void ResetSelectionLock()
    {
        m_selectionLock.Unlock();
        m_lockVersion++;
    }

    internal void AdvancePropertyDrawers(bool selectionIsCurrent)
    {
        bool visible = IsInspectorVisible();
        if (visible && !m_inspectorWasVisible)
        {
            m_requestRefresh();
        }
        m_inspectorWasVisible = visible;
        if (!selectionIsCurrent || !visible)
        {
            ClearPropertyDrawers();
            return;
        }
        RealizeVisibleSections();
        foreach ((EditorPanelContent content, StackPanel field) in m_propertyDrawers)
        {
            if (field.IsEffectivelyVisible && !m_interactions.AdvancePropertyDrawer(content))
            {
                m_requestRefresh();
            }
        }
        m_updateNativeDocumentActions?.Invoke();
        AdvanceAudioClipPreview();
        m_audioMixer?.Refresh();
    }

    internal void ClearPropertyDrawers()
    {
        m_sectionRows.Clear();
        m_deferredSections.Clear();
        m_updateNativeDocumentActions = null;
        m_audioClipPreview?.Release();
        m_audioClipPreview = null;
        m_unavailableAudioClip = null;
        m_audioMixer?.Release();
        m_audioMixer = null;
        foreach ((EditorPanelContent content, StackPanel field) in m_propertyDrawers)
        {
            m_interactions.ClosePropertyDrawer(content);
            field.Children.Clear();
        }
        m_propertyDrawers.Clear();
    }

    private void RefreshInspectorContent(
        object? selected,
        int count,
        SceneObjectSnapshot[] sceneSelection,
        bool projectionOnly
    ) {
        if (TryRefreshShader(selected, count))
        {
            ClearPropertyProjectionTargets();
            return;
        }
        if (m_inspectorProperties.Children.Contains(m_shaderInspector))
        {
            m_shaderInspector.Reset();
            m_shaderHeaderTitle = null;
        }
        if (TryRefreshAnimation(selected) || TryRefreshAnimationAsset(selected, count))
        {
            ClearPropertyProjectionTargets();
            return;
        }
        if (TryRefreshModule(selected) || TryRefreshAssetChild(selected, count)
            || TryRefreshDataAsset(selected, count) || TryRefreshAssetSelection(selected, count)
        ) {
            ClearPropertyProjectionTargets();
            return;
        }
        if (count == 1 && sceneSelection.Length == 0 && selected is not null
            && m_interactions.TryGetModule(out AssetFallbackInspection? fallback)
            && fallback is not null
        ) {
            ClearPropertyProjectionTargets();
            FinishInspectorEdit(cancel: true);
            ClearPropertyDrawers();
            m_inspectorSelection = [];
            m_typeIcons.Clear();
            m_inspectorInputs.Clear();
            m_inspectorProperties.Children.Clear();
            var (kind, rows, diagnostics) = fallback.Inspect(default, selected);
            m_inspectorHeader.Content = CreateInspectorTitleHeader(EditorIcon.Create(EditorIcon.Resolve(IconIDs.FILE)), kind);
            AddFallbackRows(rows, diagnostics);
            return;
        }
        Refresh(sceneSelection, projectionOnly);
    }

    private void Refresh(
        SceneObjectSnapshot[] selection,
        bool projectionOnly
    ) {
        Guid generation = m_interactions.Describe(SceneActionIDs.SET_PROPERTY).FirstOrDefault()?.generation ?? Guid.Empty;
        (EditorObjectReference reference, bool editable)[] current = selection.Select(item => (item.reference, item.isEditable)).ToArray();
        bool sameSelection = m_inspectorSelection.SequenceEqual(current);
        SceneObjectSnapshot[] presentation = CapturePresentation(selection);
        // Tag and layer choices come from project settings rather than the selected elements.
        long settingsRevision = m_interactions.TryGetModule(out ProjectSettingsEditor? settings) && settings is not null
                                ? settings.revision
                                : 0;
        if (projectionOnly && sameSelection && m_inspectorGeneration == generation
            && m_inspectorSettingsRevision == settingsRevision && PresentsSameElements(presentation, m_inspectorPresentation)
        ) {
            // Play publishes property values separately, so an unchanged structure keeps its controls.
            return;
        }
        if (sameSelection && m_inspectorGeneration == generation && (m_inspectorEditInput is not null || m_colorFlyout is not null))
        {
            return;
        }
        // Empty deferred rows would shrink the scroll extent and clamp the offset before the next layout.
        Dictionary<EditorObjectReference, double>? heights = sameSelection && Offset.Y > 0
            ? m_sectionRows.ToDictionary(pair => pair.Key, pair => pair.Value.Bounds.Height)
            : null;
        ClearPropertyProjectionTargets();
        m_colorFlyout?.Hide();
        FinishInspectorEdit(cancel: !sameSelection || m_inspectorGeneration != generation);
        ClearPropertyDrawers();

        (EditorObjectReference target, string property, string axis)? focus = null;
        ToggleButton? focusedDisclosure = null;
        int caret = 0;
        if (sameSelection)
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is ToggleButton
                { Tag: EditorObjectReference } disclosure && m_inspectorProperties.IsVisualAncestorOf(disclosure)
            ) {
                focusedDisclosure = disclosure;
            }
            foreach (var entry in m_inspectorInputs)
            {
                if (entry.Value.IsFocused)
                {
                    focus = entry.Key;
                    caret = entry.Value.CaretIndex;
                    break;
                }
            }
        }
        else
        {
            m_collapsedInspectorSections.Clear();
            m_collapsedPropertyGroups.Clear();
            Offset = default;
        }

        m_inspectorSelection = current;
        m_inspectorGeneration = generation;
        m_inspectorPresentation = presentation;
        m_inspectorSettingsRevision = settingsRevision;
        m_typeIcons.Clear();
        m_inspectorInputs.Clear();
        m_inspectorProperties.Children.Clear();
        if (selection.Length == 0)
        {
            ShowEmptyInspector();
            return;
        }

        if (selection.Length > 1)
        {
            AddBatchInspector(selection);
        }
        else
        {
            AddSingleInspector(selection[0], presentation.AsSpan(1), focus?.target, heights);
        }

        if (focus is { } key && m_inspectorInputs.TryGetValue(key, out TextBox? input) && input.Focus())
        {
            input.CaretIndex = Math.Min(caret, input.Text?.Length ?? 0);
        }
        else if (focusedDisclosure is not null)
        {
            NavigationMethod navigation = focusedDisclosure.Classes.Contains(":focus-visible")
                                          ? NavigationMethod.Tab
                                          : NavigationMethod.Unspecified;
            m_inspectorProperties.GetVisualDescendants()
                .OfType<ToggleButton>()
                .FirstOrDefault(button => Equals(button.Tag, focusedDisclosure.Tag))
                ?.Focus(navigation);
        }
    }

    private SceneObjectSnapshot[] CapturePresentation(SceneObjectSnapshot[] selection)
    {
        List<SceneObjectSnapshot> presentation = [];
        foreach (SceneObjectSnapshot item in selection)
        {
            presentation.Add(item);
            string? members = item.kind switch
            {
                SceneObjectKind.Object => "scene/components",
                SceneObjectKind.Scene => "scene/systems",
                _ => null
            };
            if (members is not null)
            {
                presentation.AddRange(m_panelQuery.Capture<SceneObjectSnapshot>(members, [item.reference]));
            }
        }
        return presentation.ToArray();
    }

    private void AddSingleInspector(
        SceneObjectSnapshot target,
        ReadOnlySpan<SceneObjectSnapshot> members,
        EditorObjectReference? focusedTarget,
        Dictionary<EditorObjectReference, double>? heights
    ) {
        m_inspectorHeader.Content = CreateInspectorHeader(target);
        if (CreateSceneInspector(target, isTransform: false) is { } custom)
        {
            m_inspectorProperties.Children.Add(custom);
            return;
        }
        var rows = new StackPanel { Classes = { "inspector-fields" } };
        AddPropertyRows(rows, [target], isTransform: false);
        m_inspectorProperties.Children.Add(rows);
        // Commands must survive replacement of the projected property rows.
        AddAuthoringCommands(m_inspectorProperties, target);
        if (target.kind == SceneObjectKind.Object)
        {
            bool compactBody = m_inspectorProperties.Children.Count == 1
                               && (rows.Children.Count == 0 || m_playSections is [{ fields.Count: 0 }]);
            AddInspectorSections(members, focusedTarget, heights, compactBody);
            m_inspectorProperties.Children.Add(CreateAddSceneElement(target.reference, SceneObjectKind.Component));
        }
        else if (target.kind == SceneObjectKind.Scene)
        {
            AddInspectorSections(members, focusedTarget, heights);
            m_inspectorProperties.Children.Add(CreateAddSceneElement(target.reference, SceneObjectKind.System));
        }
    }

    private TextBlock CreateTypeIcon(
        Guid typeID,
        string fallbackID
    ) => CreateTrackedIcon(icons => icons.GetTypeIcon(typeID, fallbackID), fallbackID);

    private TextBlock CreateTrackedIcon(
        Func<EditorTypeIcons, EditorIcon> resolve,
        string fallbackID
    ) {
        EditorIcon icon = m_interactions.TryGetModule(out EditorTypeIcons? icons) && icons is not null
                          ? resolve(icons)
                          : EditorIcon.Resolve(fallbackID);
        TextBlock label = EditorIcon.Create(icon);
        m_typeIcons.Add((resolve, label));
        return label;
    }

    private Control CreateInspectorHeader(SceneObjectSnapshot target)
    {
        string fallback = target.kind == SceneObjectKind.Scene ? IconIDs.SCENE : IconIDs.OBJECT;
        CheckBox? toggle = target.isEnabled is { } active
                           ? CreateInspectorToggle(target, active, "Active")
                           : null;
        TextBox name = CreateInspectorInput(target.reference, "name", string.Empty, "Name", target.name);
        bool workerOwned = m_context.modules.Get<SceneQueries>().IsCurrentPlayReference(target.reference);
        name.IsReadOnly = !target.isEditable;
        Func<bool> selectionIsCurrent = TrackInspectorSelection();
        ConnectInspectorInput(name, "Rename " + (target.kind == SceneObjectKind.Scene ? "Scene" : "GameObject"), text =>
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                SetInspectorError(name, "Enter a name.");
                return;
            }
            if (!workerOwned)
            {
                UpdateInspectorEdit(name, SceneActionIDs.RENAME, text, target.reference);
            }
            else if (text != target.name)
            {
                QueueInspectorAction(
                    SceneActionIDs.RENAME,
                    text,
                    [target.reference],
                    () => (
                        IsInspectorVisible() && selectionIsCurrent()
                        && FindSceneInspectorTarget(target.reference) is { isEditable: true } current && current.name == target.name
                    )
                );
            }
        }, submitOnCommit: workerOwned);
        StackPanel header = CreateInspectorHeaderSurface(CreateTypeIcon(target.typeID, fallback), name, toggle);

        if (target.tag is { } tag && target.layerIndex is { } layerIndex
            && m_interactions.TryGetModule(out ProjectSettingsEditor? settings) && settings is not null
        ) {
            GameTagCatalog tags = (GameTagCatalog)settings.Get(GameTagCatalog.settingID);
            GameLayerCatalog layers = (GameLayerCatalog)settings.Get(GameLayerCatalog.settingID);
            string[] tagOptions = tags.GetTags().Append(tag).Distinct(StringComparer.Ordinal).ToArray();
            List<(int index, string name)> layerOptions = layers
                .GetDefinitions()
                .Select(definition => (definition.layer.index, definition.name))
                .ToList();
            if (!layerOptions.Any(layer => layer.index == layerIndex))
            {
                layerOptions.Add((layerIndex, $"Layer {layerIndex}"));
            }
            ComboBox tagField = CreateInspectorChoice(tagOptions, Array.IndexOf(tagOptions, tag), "Tag");
            SetMetadataAvailability(tagField, SceneActionIDs.SET_OBJECT_TAG, tag, "Tag");
            tagField.SelectionChanged += (
                _,
                _
            ) =>
            {
                if (tagField.SelectedItem is string selected)
                {
                    QueueInspectorAction(SceneActionIDs.SET_OBJECT_TAG, selected, target.reference);
                }
            };
            ComboBox layerField = CreateInspectorChoice(
                layerOptions.Select(layer => layer.name).ToArray(),
                layerOptions.FindIndex(layer => layer.index == layerIndex),
                "Layer"
            );
            SetMetadataAvailability(layerField, SceneActionIDs.SET_OBJECT_LAYER, layerIndex, "Layer");
            layerField.SelectionChanged += (
                _,
                _
            ) =>
            {
                if (layerField.SelectedIndex >= 0)
                {
                    QueueInspectorAction(SceneActionIDs.SET_OBJECT_LAYER, layerOptions[layerField.SelectedIndex].index, target.reference);
                }
            };
            var classification = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*"),
                RowDefinitions = new RowDefinitions("Auto,Auto"),
                ColumnSpacing = 5
            };
            TextBlock layerLabel = InspectorLabel("Layer");
            AddInspectorCell(classification, InspectorLabel("Tag"), 0);
            AddInspectorCell(classification, tagField, 1);
            AddInspectorCell(classification, layerLabel, 2);
            AddInspectorCell(classification, layerField, 3);
            classification.SizeChanged += (
                _,
                args
            ) =>
            {
                bool narrow = args.NewSize.Width < 244;
                classification.ColumnDefinitions[2].Width = narrow ? new GridLength(0) : GridLength.Auto;
                classification.ColumnDefinitions[3].Width = narrow ? new GridLength(0) : GridLength.Star;
                classification.RowSpacing = narrow ? 3 : 0;
                Grid.SetColumn(layerLabel, narrow ? 0 : 2);
                Grid.SetRow(layerLabel, narrow ? 1 : 0);
                Grid.SetColumn(layerField, narrow ? 1 : 3);
                Grid.SetRow(layerField, narrow ? 1 : 0);
            };
            header.Children.Add(classification);

            void SetMetadataAvailability(
                ComboBox field,
                string action,
                object value,
                string label
            ) {
                EditorActionAvailability availability = m_interactions.Query(
                    m_interactions.CreateRequest(action, value, [target.reference])
                );
                field.IsEnabled = availability.canExecute;
                ToolTip.SetTip(field, availability.canExecute ? label : availability.reason);
                ToolTip.SetShowOnDisabled(field, true);
            }
        }
        return header;
    }

    private void AddInspectorSections(
        ReadOnlySpan<SceneObjectSnapshot> sections,
        EditorObjectReference? focusedTarget,
        Dictionary<EditorObjectReference, double>? heights,
        bool compactBody = false
    ) {
        // Reserve room for the Play status, component band and first row in logical pixels.
        const int FIRST_ROW_HEIGHT = 96;
        foreach (SceneObjectSnapshot item in sections)
        {
            var rows = new StackPanel { Classes = { "inspector-fields" } };
            if (m_collapsedInspectorSections.Contains(item.reference))
            {
                m_inspectorProperties.Children.Add(CreateInspectorSection(item, rows, singleTarget: true));
                continue;
            }
            m_sectionRows[item.reference] = rows;
            bool firstTransform = compactBody && item.reference == sections[0].reference
                                  && item.typeName == typeof(SceneTransform).FullName
                                  && Offset.Y == 0 && Viewport.Height >= FIRST_ROW_HEIGHT && IsInspectorVisible();
            if (item.reference == focusedTarget || firstTransform)
            {
                PopulateSection(rows, item);
            }
            else
            {
                rows.MinHeight = heights?.GetValueOrDefault(item.reference) ?? 0;
                m_deferredSections.Add((rows, item));
            }
            m_inspectorProperties.Children.Add(CreateInspectorSection(item, rows, singleTarget: true));
        }
    }

    private void RealizeVisibleSections()
    {
        if (m_deferredSections.Count == 0 || !IsArrangeValid) return;
        for (int index = 0; index < m_deferredSections.Count; index++)
        {
            var (rows, item) = m_deferredSections[index];
            if (!rows.IsEffectivelyVisible || !rows.IsArrangeValid || rows.TranslatePoint(default, this) is not { } origin)
            {
                continue;
            }
            if (origin.Y > Bounds.Height) break;
            if (origin.Y + rows.Bounds.Height < 0) continue;
            m_deferredSections.RemoveAt(index);
            rows.MinHeight = 0;
            PopulateSection(rows, item);
            // Wait for the new height before deciding which following sections intersect the viewport.
            break;
        }
    }

    private void PopulateSection(
        StackPanel rows,
        SceneObjectSnapshot item
    ) {
        if (item.isMissing)
        {
            rows.Children.Add(new TextBlock { Text = "Missing type", TextWrapping = TextWrapping.Wrap });
        }
        else
        {
            bool isTransform = item.typeName == typeof(SceneTransform).FullName;
            if (CreateSceneInspector(item, isTransform) is { } custom)
            {
                rows.Children.Add(custom);
            }
            else
            {
                AddPropertyRows(rows, [item], isTransform);
            }
        }
        if (!rows.Children.Any(static child => child is AvaloniaAssetEditor))
        {
            AddAuthoringCommands(rows, item);
        }
    }

    private void AddAuthoringCommands(
        StackPanel rows,
        SceneObjectSnapshot target
    ) {
        if (!target.isEditable || !m_interactions.DescribeQueries("authoring/commands").Any())
        {
            return;
        }
        EditorObjectReference reference = target.reference;
        foreach (AuthoringCommandSnapshot command in m_panelQuery.Capture<AuthoringCommandSnapshot>(
            "authoring/commands",
            [reference]
        )) {
            var input = new TextBox { PlaceholderText = command.title };
            var button = new Button { Content = command.title };
            AutomationProperties.SetName(input, command.title + " input");
            button.Click += (
                _,
                _
            ) =>
            {
                var invocation = new AuthoringInvocation
                {
                    id = command.id,
                    generation = command.generation,
                    revision = command.revision,
                    input = input.Text ?? string.Empty
                };
                m_execute(m_interactions.CreateRequest("authoring/invoke", invocation, [reference]), null);
            };
            rows.Children.Add(input);
            rows.Children.Add(button);
        }
    }

    private Grid CreateInspectorSection(
        SceneObjectSnapshot item,
        StackPanel rows,
        bool singleTarget = false
    ) {
        string title = ShortTypeName(item.name);
        bool isTransform = item.typeName == typeof(SceneTransform).FullName;
        Control? enabledToggle = singleTarget && item.isEnabled is { } enabled
                                 ? CreateInspectorToggle(item, enabled, $"Enable {title}")
                                 : null;

        MenuFlyout? menu = null;
        if (singleTarget && item.kind is SceneObjectKind.Component or SceneObjectKind.System)
        {
            bool component = item.kind == SceneObjectKind.Component;
            var reset = new EditorActionRequest(component ? SceneActionIDs.RESET_COMPONENT : SceneActionIDs.RESET_SYSTEM, [item.reference]);
            var remove = new EditorActionRequest(
                component ? SceneActionIDs.REMOVE_COMPONENT : SceneActionIDs.REMOVE_SYSTEM,
                [item.reference]
            );
            if (!item.isMissing && m_interactions.Query(reset).canExecute)
            {
                menu = new MenuFlyout();
                menu.Items.Add(CreateSceneElementMenuItem("Reset", reset));
            }
            if (!isTransform && m_interactions.Query(remove).canExecute)
            {
                if (menu is not null)
                {
                    menu.Items.Add(new Separator());
                }
                menu ??= new MenuFlyout();
                menu.Items.Add(CreateSceneElementMenuItem(component ? "Remove Component" : "Remove System", remove));
            }
        }
        return AvaloniaInspectorControls.CreateInspectorSection(
            title,
            rows,
            item.typeName,
            !m_collapsedInspectorSections.Contains(item.reference),
            expanded =>
            {
                if (expanded)
                {
                    _ = m_collapsedInspectorSections.Remove(item.reference);
                }
                else
                {
                    _ = m_collapsedInspectorSections.Add(item.reference);
                }
                m_requestRefresh();
            },
            menu,
            icon: CreateTypeIcon(item.typeID, IconIDs.COMPONENT),
            enabledToggle: enabledToggle,
            fullWidth: item.kind is SceneObjectKind.Component or SceneObjectKind.System
        );
    }

    private MenuItem CreateSceneElementMenuItem(
        string label,
        EditorActionRequest request
    ) {
        var item = new MenuItem { Header = label };
        item.Click += (
            _,
            _
        ) => m_enqueue(() => m_execute(request, null));
        return item;
    }

    private Button CreateAddSceneElement(
        EditorObjectReference target,
        SceneObjectKind kind
    ) {
        bool component = kind == SceneObjectKind.Component;
        string action = component ? SceneActionIDs.ADD_COMPONENT : SceneActionIDs.ADD_SYSTEM;
        var search = new TextBox { Classes = { "inspector-input" }, PlaceholderText = component ? "Search components" : "Search systems" };
        var options = new StackPanel();
        var flyout = new Flyout
        {
            Content = new StackPanel
            {
                Width = 240,
                Spacing = 6,
                Children = { search, new ScrollViewer { MaxHeight = 250, Content = options } }
            }
        };
        List<SceneTypeSnapshot> types = [];
        void Filter()
        {
            options.Children.Clear();
            foreach (SceneTypeSnapshot type in types)
            {
                if (type.name == typeof(SceneTransform).FullName
                    || !type.name.Contains(search.Text ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                ) {
                    continue;
                }
                EditorActionRequest request = m_interactions.CreateRequest(action, new TypeRef(type.typeID), [target]);
                EditorActionAvailability availability = m_interactions.Query(request);
                var add = new Button
                {
                    Content = ShortTypeName(type.name),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = availability.canExecute
                };
                ToolTip.SetTip(add, availability.canExecute ? type.name : availability.reason);
                add.Click += (
                    _,
                    _
                ) =>
                {
                    m_enqueue(() => m_execute(request, null));
                    flyout.Hide();
                };
                options.Children.Add(add);
            }
            if (options.Children.Count == 0)
            {
                options.Children.Add(new TextBlock { Text = "No matching types", Margin = new Thickness(4) });
            }
        }
        flyout.Opening += (
            _,
            _
        ) =>
        {
            List<SceneTypeSnapshot> availableTypes = m_panelQuery.Capture<SceneTypeSnapshot>(
                "scene/types",
                argumentJson: JsonSerializer.Serialize(kind.ToString())
            );
            types = availableTypes
                .OrderBy(type => ShortTypeName(type.name), StringComparer.OrdinalIgnoreCase)
                .ToList();
            search.Text = string.Empty;
            Filter();
        };
        flyout.Opened += (
            _,
            _
        ) => search.Focus();
        search.TextChanged += (
            _,
            _
        ) => Filter();
        return new Button
        {
            Classes = { "inspector-add" },
            Content = component ? "Add Component" : "Add System",
            Flyout = flyout,
            HorizontalAlignment = HorizontalAlignment.Center
        };
    }

    private Control CreateScenePropertyRow(
        SceneObjectSnapshot target,
        ScenePropertySnapshot property,
        string title,
        bool isTransform,
        Type? drawerType,
        PropertyField? binding = null
    ) {
        bool CanEdit() => property.isProjected ? property.canWrite : target.isEditable;
        if (drawerType is not null && CreateInspectorDrawer(target, property, title, drawerType, CanEdit) is { } drawer)
        {
            return drawer;
        }
        bool canEdit = CanEdit() && (binding?.editable ?? true);
        if (canEdit && binding is { peers: null } && property.canWrite && property.json is not null
            && m_interactions.TryGetModule(out SceneEdits? edits)
            && m_interactions.TryGetModule(out DataAssetDocuments? assets) && assets is not null
            && edits?.OpenPropertyEditor(target, property.inspection.name) is { } editor
        ) {
            var view = new AvaloniaAssetEditor(editor.PresentAsync, assets.ReadImage, m_resolveAssetDrag, () => editor.revision);
            view.DetachedFromVisualTree += (
                _,
                _
            ) => editor.Dispose();
            return view;
        }
        Control field = CreatePropertyField(
            binding?.targets ?? [target.reference],
            property,
            title,
            isTransform && property.inspection.name == "localRotation",
            canEdit,
            binding
        );
        if (property.isProjected && property.json is not null)
        {
            string reason = property.readOnlyReason;
            if (reason.Length == 0 && !canEdit)
            {
                reason = "This selection is read-only.";
            }
            if (reason.Length != 0)
            {
                ToolTip.SetTip(field, reason);
                ToolTip.SetShowOnDisabled(field, true);
            }
        }
        return CreateInspectorPropertyRow(property, title, field);
    }

    private List<ScenePropertySnapshot> CaptureInspectorProperties(EditorObjectReference target)
    {
        m_propertyProjectionTargets.Add(target);
        List<ScenePropertySnapshot> rows = [];
        SceneQueries queries = m_context.modules.Get<SceneQueries>();
        const int PAGE = 1000;
        do
        {
            IReadOnlyList<ScenePropertySnapshot> page = queries.GetProperties(target, rows.Count, PAGE);
            rows.AddRange(page);
            if (page.Count < PAGE)
            {
                return rows;
            }
        }
        while (true);
    }

    private Control? CreateInspectorDrawer(
        SceneObjectSnapshot target,
        ScenePropertySnapshot property,
        string title,
        Type drawerType,
        Func<bool> canSubmit
    ) {
        if (m_inspectorGeneration == Guid.Empty || property.json is not { } json)
        {
            return null;
        }
        var inspectorTarget = new EditorInspectorTarget(reference: target.reference);
        Func<bool> targetIsCurrent = TrackInspectorTarget(inspectorTarget);
        bool IsCurrent() => IsInspectorVisible() && targetIsCurrent();
        bool CanWrite() => !property.inspection.isReadOnly && canSubmit() && IsCurrent();
        Control? drawer = CreateRegisteredField(
            drawerType,
            inspectorTarget,
            property.inspection.name,
            json,
            value =>
            {
                if (CanWrite())
                {
                    ApplyPropertyEdit(null, [target.reference], property, value, isCurrent: CanWrite);
                }
            },
            title,
            property.inspection.tooltip,
            IsCurrent
        );
        if (drawer is not null)
        {
            drawer.IsEnabled = CanWrite();
        }
        return drawer;
    }

    private bool IsInspectorVisible()
        => m_inspectorProperties.IsEffectivelyVisible && TopLevel.GetTopLevel(m_inspectorProperties) is not null;

    private CheckBox CreateInspectorToggle(
        SceneObjectSnapshot target,
        bool value,
        string label
    ) {
        EditorActionAvailability availability = m_interactions.Query(
            m_interactions.CreateRequest(SceneActionIDs.SET_ENABLED, !value, [target.reference])
        );
        var toggle = new CheckBox { Classes = { "inspector-toggle" }, IsChecked = value, IsEnabled = availability.canExecute };
        AutomationProperties.SetName(toggle, label);
        ToolTip.SetTip(toggle, availability.canExecute ? label : availability.reason);
        ToolTip.SetShowOnDisabled(toggle, true);
        toggle.IsCheckedChanged += (
            _,
            _
        ) => QueueInspectorAction(SceneActionIDs.SET_ENABLED, toggle.IsChecked == true, target.reference);
        return toggle;
    }

    private StackPanel CreateInspectorHeaderSurface(
        TextBlock icon,
        Control title,
        Control? toggle = null,
        string? details = null
    ) {
        var header = new StackPanel { Classes = { "inspector-header" } };
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(toggle is null ? "32,*,Auto" : "*,24,Auto,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 4
        };
        icon.Classes.Add("object-icon");
        row.Children.Add(icon);
        if (toggle is not null)
        {
            Grid.SetColumn(icon, 1);
            Grid.SetColumn(toggle, 2);
            row.Children.Add(toggle);
        }
        int titleColumn = toggle is null ? 1 : 0;
        Grid.SetColumn(title, titleColumn);
        row.Children.Add(title);
        if (m_lockButton.Parent is Grid previous)
        {
            previous.Children.Remove(m_lockButton);
        }
        Grid.SetColumn(m_lockButton, row.ColumnDefinitions.Count - 1);
        row.Children.Add(m_lockButton);
        if (m_inspectorHeaderActions.Parent is Grid previousActions)
        {
            previousActions.Children.Remove(m_inspectorHeaderActions);
        }
        SetInspectorHeaderActions(null);
        var detailsRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        if (details is not null)
        {
            Grid.SetRowSpan(icon, 2);
            detailsRow.Children.Add(new TextBlock
            {
                Classes = { "secondary" },
                Text = details,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            });
        }
        Grid.SetColumn(m_inspectorHeaderActions, 1);
        detailsRow.Children.Add(m_inspectorHeaderActions);
        Grid.SetRow(detailsRow, 1);
        Grid.SetColumn(detailsRow, titleColumn);
        Grid.SetColumnSpan(detailsRow, row.ColumnDefinitions.Count - titleColumn);
        row.Children.Add(detailsRow);
        header.Children.Add(row);
        return header;
    }

    private void SetInspectorHeaderActions(Control? actions)
    {
        m_inspectorHeaderActions.Content = actions;
        m_inspectorHeaderActions.IsVisible = actions is not null;
    }

    private Control CreateInspectorTitleHeader(
        TextBlock icon,
        string name,
        string? details = null
    ) => CreateInspectorTitleHeader(icon, new EditorIconText { Text = name }, details);

    private Control CreateInspectorTitleHeader(
        TextBlock icon,
        TextBlock title,
        string? details = null
    ) {
        title.FontWeight = FontWeight.SemiBold;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        return CreateInspectorHeaderSurface(icon, title, details: details);
    }

    private void ShowEmptyInspector()
        => m_inspectorHeader.Content = CreateInspectorTitleHeader(
            EditorIcon.Create(EditorIcon.INSPECTOR),
            "Inspector",
            isSelectionLocked ? "The locked selection is unavailable" : "Select an item to inspect"
        );

    private static SceneObjectSnapshot[] ResolveSceneSelection(
        SceneQueries? queries,
        IReadOnlyList<EditorObjectReference> references
    ) {
        if (queries is null || references.Count == 0) return [];
        var selection = new SceneObjectSnapshot[references.Count];
        for (int index = 0; index < references.Count; index++)
        {
            if (queries.FindHierarchyTarget(references[index]) is not { } item) return [];
            selection[index] = item;
        }
        return selection;
    }

    private static ComboBox CreateInspectorChoice(
        IReadOnlyList<string> items,
        int index,
        string label
    ) {
        var choice = new ComboBox { Classes = { "inspector-input" }, ItemsSource = items, SelectedIndex = index };
        AutomationProperties.SetName(choice, label);
        return choice;
    }

    private static TextBlock InspectorLabel(string text)
        => new()
    {
        Text = text,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static void AddInspectorCell(
        Grid grid,
        Control content,
        int column
    ) {
        Grid.SetColumn(content, column);
        grid.Children.Add(content);
    }

    private static bool IsInspectorPropertyVisible(
        SceneObjectSnapshot target,
        ScenePropertySnapshot property
    ) => SceneQueries.IsInspectorPropertyRowVisible(target.kind, target.isEnabled is not null, property.inspection);

    private static string ShortTypeName(string name) => name[(name.LastIndexOf('.') + 1)..];

    private static int TransformOrder(string name)
        => name switch
    {
        "localPosition" => 0,
        "localRotation" => 1,
        "localScale" => 2,
        _ => 3
    };
}

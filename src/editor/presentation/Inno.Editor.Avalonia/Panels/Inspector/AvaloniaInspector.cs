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
using Inno.Core.Settings;
using Inno.Editor.Animation;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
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
    private readonly EditorIcons m_icons = new();
    private readonly InspectorCollectionKeys m_collectionKeys = new();
    private readonly AvaloniaFormFields m_formFields = new();
    private readonly AvaloniaPanelQuery m_panelQuery = new();
    private readonly AvaloniaInspectorControls m_inspectorControls = new();
    private readonly AvaloniaContentControls m_contentControls = new();
    private readonly InspectorColorText m_colorText = new();
    private readonly AnimationParameterControls m_parameterControls = new();
    private readonly AnimationSelection m_animationSelection = new();
    private readonly InspectionMetadata m_inspectionMetadata = new();
    private readonly EditorDisplayNames m_editorDisplayNames = new();
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly IEditorInteractionHost m_interactions;
    private readonly EditorContext m_context;
    private readonly Action<Action> m_enqueue;
    private readonly Action<EditorActionRequest, string?> m_execute;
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
    private readonly Func<DragEventArgs, Guid?> m_resolveAssetDrag;
    private readonly List<(Func<EditorTypeIcons, EditorIcon> resolve, TextBlock label)> m_typeIcons = [];
    private (EditorObjectReference reference, bool editable)[] m_inspectorSelection = [];
    private Guid m_inspectorGeneration;
    private bool m_inspectorWasVisible;

    internal AvaloniaInspector(
        EditorContext context,
        IEditorInteractionHost interactions,
        AvaloniaPresentationContext presentation,
        Action<Action> enqueue,
        Action<EditorActionRequest, string?> execute,
        Action requestRefresh,
        Func<string?> readStatus,
        Action<string?> reportStatus,
        Func<DragEventArgs, Guid?> resolveAssetDrag,
        Action<EditorObjectReference> openSource
    ) {
        m_context = context;
        m_interactions = interactions;
        m_shaderInspector = new AvaloniaShaderInspector(interactions, presentation, enqueue, openSource);
        m_enqueue = enqueue;
        m_execute = execute;
        m_requestRefresh = requestRefresh;
        m_readStatus = readStatus;
        m_reportStatus = reportStatus;
        m_resolveAssetDrag = resolveAssetDrag;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Content = m_inspectorProperties;
        this.panel = CreatePanel();
        ShowEmptyInspector();
    }

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    internal Dictionary<string, string[]> collectionOrders { get; set; } = new(StringComparer.Ordinal);

    internal bool isEditing => m_inspectorGesture?.isActive == true;

    internal void RefreshIcons(EditorTypeIcons icons)
    {
        foreach ((Func<EditorTypeIcons, EditorIcon> resolve, TextBlock label) in m_typeIcons)
        {
            m_icons.SetGlyph(label, resolve(icons));
        }
    }

    internal void RefreshSelection(
        SceneObjectSnapshot[] sceneSelection,
        Func<EditorObjectReference, SceneObjectSnapshot?> findScene,
        bool refreshLockedSelection
    ) {
        object? selected = m_interactions.selection.selectedTarget;
        if (!ReferenceEquals(selected, m_activeShaderSelection))
        {
            m_activeShaderSelection = null;
        }
        int count = m_interactions.selection.count;
        if (m_selectionLock.target is { } locked)
        {
            if (!refreshLockedSelection)
            {
                return;
            }
            (selected, count, sceneSelection) = ResolveLockedSelection(locked, findScene);
        }
        RefreshLockButton(selected, sceneSelection);
        bool restoreLockFocus = m_lockButton.IsFocused;
        NavigationMethod lockNavigation = m_lockButton.Classes.Contains(":focus-visible")
                                          ? NavigationMethod.Tab
                                          : NavigationMethod.Unspecified;
        RefreshInspectorContent(selected, count, sceneSelection);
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
        foreach ((EditorPanelContent content, StackPanel field) in m_propertyDrawers)
        {
            if (field.IsEffectivelyVisible && !m_interactions.AdvancePropertyDrawer(content))
            {
                m_requestRefresh();
            }
        }
        m_updateNativeDocumentActions?.Invoke();
    }

    internal void ClearPropertyDrawers()
    {
        m_updateNativeDocumentActions = null;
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
        SceneObjectSnapshot[] sceneSelection
    ) {
        if (TryRefreshShader(selected, count))
        {
            return;
        }
        if (m_inspectorProperties.Children.Contains(m_shaderInspector))
        {
            m_shaderInspector.Reset();
            m_shaderHeaderTitle = null;
        }
        if (TryRefreshAnimation(selected) || TryRefreshAnimationAsset(selected, count))
        {
            return;
        }
        if (TryRefreshModule(selected) || TryRefreshAssetChild(selected, count)
            || TryRefreshDataAsset(selected, count) || TryRefreshAssetSelection(selected, count)
        ) {
            return;
        }
        if (count == 1 && sceneSelection.Length == 0 && selected is not null
            && m_interactions.TryGetModule(out AssetFallbackInspection? fallback)
            && fallback is not null
        ) {
            FinishInspectorEdit();
            ClearPropertyDrawers();
            m_inspectorSelection = [];
            m_typeIcons.Clear();
            m_inspectorInputs.Clear();
            m_inspectorProperties.Children.Clear();
            var (kind, rows, diagnostics) = fallback.Inspect(default, selected);
            m_inspectorHeader.Content = CreateInspectorTitleHeader(m_icons.Create(m_icons.Resolve(IconIDs.FILE)), kind);
            AddFallbackRows(rows, diagnostics);
            return;
        }
        Refresh(sceneSelection);
    }

    private void Refresh(SceneObjectSnapshot[] selection)
    {
        Guid generation = m_interactions.Describe(SceneActionIDs.SET_PROPERTY).FirstOrDefault()?.generation ?? Guid.Empty;
        (EditorObjectReference reference, bool editable)[] current = selection.Select(item => (item.reference, item.isEditable)).ToArray();
        bool sameSelection = m_inspectorSelection.SequenceEqual(current);
        if (sameSelection && m_inspectorGeneration == generation && (m_inspectorEditInput is not null || m_colorFlyout is not null))
        {
            return;
        }
        m_colorFlyout?.Hide();
        FinishInspectorEdit();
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
        }

        m_inspectorSelection = current;
        m_inspectorGeneration = generation;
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
            AddSingleInspector(selection[0]);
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

    private void AddSingleInspector(SceneObjectSnapshot target)
    {
        m_inspectorHeader.Content = CreateInspectorHeader(target);
        if (CreateSceneInspector(target, isTransform: false) is { } custom)
        {
            m_inspectorProperties.Children.Add(custom);
            return;
        }
        var rows = new StackPanel { Classes = { "inspector-fields" } };
        AddPropertyRows(rows, target, isTransform: false);
        AddAuthoringCommands(rows, target);
        if (rows.Children.Count != 0)
        {
            m_inspectorProperties.Children.Add(rows);
        }
        if (target.kind == SceneObjectKind.Object)
        {
            AddInspectorSections("scene/components", target.reference);
            if (target.isEditable)
            {
                m_inspectorProperties.Children.Add(CreateAddComponent(target.reference));
            }
        }
        else if (target.kind == SceneObjectKind.Scene)
        {
            AddInspectorSections("scene/systems", target.reference);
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
                          : m_icons.Resolve(fallbackID);
        TextBlock label = m_icons.Create(icon);
        m_typeIcons.Add((resolve, label));
        return label;
    }

    private Control CreateInspectorHeader(SceneObjectSnapshot target)
    {
        string fallback = target.kind == SceneObjectKind.Scene ? IconIDs.SCENE : IconIDs.OBJECT;
        CheckBox? toggle = target.isEnabled is { } active
                           ? CreateInspectorToggle(target, SceneActionIDs.SET_OBJECT_ACTIVE, active, "Active")
                           : null;
        TextBox name = CreateInspectorInput(target.reference, "name", string.Empty, "Name", target.name);
        name.IsReadOnly = !target.isEditable;
        ConnectInspectorInput(name, "Rename " + (target.kind == SceneObjectKind.Scene ? "Scene" : "GameObject"), text =>
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                SetInspectorError(name, "Enter a name.");
                return;
            }
            UpdateInspectorEdit(name, SceneActionIDs.RENAME, text, target.reference);
        });
        StackPanel header = CreateInspectorHeaderSurface(CreateTypeIcon(target.typeID, fallback), name, toggle);

        if (target.tag is { } tag && target.layerIndex is { } layerIndex
            && m_interactions.TryGetModule(out ProjectSettingsEditor? settings) && settings is not null
        ) {
            GameTagCatalog tags = (GameTagCatalog)settings.Get(new ProjectSettingID(GameTagCatalog.SETTING_PROTOCOL_ID));
            GameLayerCatalog layers = (GameLayerCatalog)settings.Get(new ProjectSettingID(GameLayerCatalog.SETTING_PROTOCOL_ID));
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
            tagField.IsEnabled = target.isEditable;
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
            layerField.IsEnabled = target.isEditable;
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
        }
        return header;
    }

    private void AddInspectorSections(
        string query,
        EditorObjectReference owner
    ) {
        List<SceneObjectSnapshot> sections = m_panelQuery.Capture<SceneObjectSnapshot>(
            m_interactions,
            m_reportStatus,
            query,
            [owner]
        );
        foreach (SceneObjectSnapshot item in sections)
        {
            var rows = new StackPanel { Classes = { "inspector-fields" } };
            if (item.isMissing)
            {
                rows.Children.Add(new TextBlock { Text = "Missing type", TextWrapping = TextWrapping.Wrap });
            }
            else
            {
                bool expanded = !m_collapsedInspectorSections.Contains(item.reference);
                bool isTransform = item.typeName == typeof(SceneTransform).FullName;
                if (expanded && CreateSceneInspector(item, isTransform) is { } custom)
                {
                    rows.Children.Add(custom);
                }
                else
                {
                    AddPropertyRows(rows, item, isTransform, allowDrawers: expanded);
                }
            }
            AddAuthoringCommands(rows, item);
            m_inspectorProperties.Children.Add(CreateInspectorSection(item, rows, singleTarget: true));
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
            m_interactions,
            m_reportStatus,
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
                                 ? CreateInspectorToggle(item, SceneActionIDs.SET_ENABLED, enabled, $"Enable {title}")
                                 : null;

        MenuFlyout? menu = null;
        if (singleTarget && item.kind == SceneObjectKind.Component && item.isEditable)
        {
            menu = new MenuFlyout();
            if (!item.isMissing)
            {
                menu.Items.Add(CreateComponentMenuItem("Reset", SceneActionIDs.RESET_COMPONENT, item.reference));
            }
            if (!isTransform)
            {
                if (menu.Items.Count > 0)
                {
                    menu.Items.Add(new Separator());
                }
                menu.Items.Add(CreateComponentMenuItem("Remove Component", SceneActionIDs.REMOVE_COMPONENT, item.reference));
            }
        }
        return m_inspectorControls.CreateInspectorSection(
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

    private MenuItem CreateComponentMenuItem(
        string label,
        string action,
        EditorObjectReference target
    ) {
        var item = new MenuItem { Header = label };
        item.Click += (
            _,
            _
        ) => m_enqueue(() => m_execute(new EditorActionRequest(action, [target]), null));
        return item;
    }

    private Button CreateAddComponent(EditorObjectReference target)
    {
        var search = new TextBox { Classes = { "inspector-input" }, PlaceholderText = "Search components" };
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
                var add = new Button { Content = ShortTypeName(type.name), HorizontalAlignment = HorizontalAlignment.Stretch };
                ToolTip.SetTip(add, type.name);
                add.Click += (
                    _,
                    _
                ) =>
                {
                    QueueInspectorAction(SceneActionIDs.ADD_COMPONENT, new TypeRef(type.typeID), target);
                    flyout.Hide();
                };
                options.Children.Add(add);
            }
            if (options.Children.Count == 0)
            {
                options.Children.Add(new TextBlock { Text = "No matching components", Margin = new Thickness(4) });
            }
        }
        flyout.Opening += (
            _,
            _
        ) =>
        {
            List<SceneTypeSnapshot> availableTypes = m_panelQuery.Capture<SceneTypeSnapshot>(
                m_interactions,
                m_reportStatus,
                "scene/types",
                argumentJson: JsonSerializer.Serialize(nameof(SceneObjectKind.Component))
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
            Content = "Add Component",
            Flyout = flyout,
            HorizontalAlignment = HorizontalAlignment.Center
        };
    }

    private void AddPropertyRows(
        StackPanel rows,
        SceneObjectSnapshot target,
        bool isTransform,
        bool allowDrawers = true
    ) {
        IEnumerable<ScenePropertySnapshot> properties = CaptureInspectorProperties(target.reference);
        Type? ownerType = ResolveSceneInspectorType(target.reference);
        if (isTransform)
        {
            properties = properties.OrderBy(property => TransformOrder(property.inspection.name));
        }
        SceneQueries queries = m_context.modules.Get<SceneQueries>();
        StackPanel group = rows;
        foreach (ScenePropertySnapshot property in properties)
        {
            string name = property.inspection.name;
            if (!queries.IsInspectorPropertyRowVisible(target.kind, target.isEnabled is not null, property.inspection))
            {
                continue;
            }

            string title = InspectorPropertyTitle(property, ownerType, isTransform);
            if (ownerType is not null && m_inspectionMetadata.Resolve(ownerType, name) is { } member)
            {
                foreach (HeaderAttribute header in m_inspectionMetadata.GetAttributes(member).OfType<HeaderAttribute>())
                {
                    var body = new StackPanel { Classes = { "inspector-group-fields" } };
                    (EditorObjectReference, string, string) key = (target.reference, name, header.title);
                    rows.Children.Add(
                        m_inspectorControls.CreateInspectorSection(
                            header.title,
                            body,
                            header.description,
                            !m_collapsedPropertyGroups.Contains(key),
                            expanded =>
                            {
                                if (expanded)
                                {
                                    _ = m_collapsedPropertyGroups.Remove(key);
                                }
                                else
                                {
                                    _ = m_collapsedPropertyGroups.Add(key);
                                }
                            },
                            fullWidth: false
                        )
                    );
                    group = body;
                }
            }
            group.Children.Add(CreateScenePropertyRow(target, property, title, isTransform, allowDrawers));
        }
    }

    private Control CreateScenePropertyRow(
        SceneObjectSnapshot target,
        ScenePropertySnapshot property,
        string title,
        bool isTransform,
        bool allowDrawers
    ) {
        if (CreateInspectorDrawer(target, property, title, allowDrawers) is { } drawer)
        {
            return drawer;
        }
        Control field = CreatePropertyField(
            [target.reference],
            property,
            title,
            isTransform && property.inspection.name == "localRotation",
            target.isEditable
        );
        return CreateInspectorPropertyRow(property, title, field);
    }

    private List<ScenePropertySnapshot> CaptureInspectorProperties(EditorObjectReference target)
        => m_panelQuery.Capture<ScenePropertySnapshot>(m_interactions, m_reportStatus, "scene/properties", [target]);

    private Control? CreateInspectorDrawer(
        SceneObjectSnapshot target,
        ScenePropertySnapshot property,
        string title,
        bool allowDrawers
    ) {
        if (!allowDrawers || !IsInspectorVisible() || !target.isEditable || property.inspection.isReadOnly
            || property.json is not { } json
        ) {
            return null;
        }
        return CreateRegisteredField(
            ResolveSceneInspectorType(target.reference),
            new EditorInspectorTarget(reference: target.reference),
            property.inspection.name,
            json,
            value => _ = ApplyPropertyEdit(null, [target.reference], property, value),
            title,
            property.inspection.tooltip
        );
    }

    private bool IsInspectorVisible()
        => m_inspectorProperties.IsEffectivelyVisible && TopLevel.GetTopLevel(m_inspectorProperties) is not null;

    private CheckBox CreateInspectorToggle(
        SceneObjectSnapshot target,
        string action,
        bool value,
        string label
    ) {
        var toggle = new CheckBox { Classes = { "inspector-toggle" }, IsChecked = value, IsEnabled = target.isEditable };
        AutomationProperties.SetName(toggle, label);
        ToolTip.SetTip(toggle, label);
        toggle.IsCheckedChanged += (
            _,
            _
        ) => QueueInspectorAction(action, toggle.IsChecked == true, target.reference);
        return toggle;
    }

    private StackPanel CreateInspectorHeaderSurface(
        TextBlock icon,
        Control title,
        Control? toggle = null,
        string? details = null
    ) {
        var header = new StackPanel { Classes = { "inspector-header" }, Spacing = 4 };
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(toggle is null ? "32,*,Auto" : "32,Auto,*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 4
        };
        icon.Classes.Add("object-icon");
        row.Children.Add(icon);
        if (toggle is not null)
        {
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);
        }
        int titleColumn = row.ColumnDefinitions.Count - 2;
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
        Grid.SetColumnSpan(detailsRow, 2);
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
    ) => CreateInspectorTitleHeader(icon, InspectorLabel(name), details);

    private Control CreateInspectorTitleHeader(
        TextBlock icon,
        TextBlock title,
        string? details = null
    ) {
        title.FontWeight = FontWeight.SemiBold;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        return CreateInspectorHeaderSurface(icon, title, details: details);
    }

    private void ShowEmptyInspector()
        => m_inspectorHeader.Content = CreateInspectorTitleHeader(
            m_icons.Create(EditorIcons.INSPECTOR),
            "Inspector",
            isSelectionLocked ? "The locked selection is unavailable" : "Select an item to inspect"
        );

    private ComboBox CreateInspectorChoice(
        IReadOnlyList<string> items,
        int index,
        string label
    ) {
        var choice = new ComboBox { Classes = { "inspector-input" }, ItemsSource = items, SelectedIndex = index };
        AutomationProperties.SetName(choice, label);
        return choice;
    }

    private TextBlock InspectorLabel(string text)
        => new()
    {
        Text = text,
        VerticalAlignment = VerticalAlignment.Center
    };

    private void AddInspectorCell(
        Grid grid,
        Control content,
        int column
    ) {
        Grid.SetColumn(content, column);
        grid.Children.Add(content);
    }

    private string ShortTypeName(string name) => name[(name.LastIndexOf('.') + 1)..];

    private int TransformOrder(string name)
        => name switch
    {
        "localPosition" => 0,
        "localRotation" => 1,
        "localScale" => 2,
        _ => 3
    };
}

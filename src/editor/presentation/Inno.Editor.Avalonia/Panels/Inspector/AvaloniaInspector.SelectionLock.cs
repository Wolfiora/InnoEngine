using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private readonly PanelSelectionLock<InspectionSelection> m_selectionLock = new();
    private readonly TextBlock m_lockIcon = new() { Classes = { "editor-glyph", "inspector-lock-icon" } };
    private readonly Button m_lockButton = new() { Classes = { "toolbar", "inspector-lock" } };
    private InspectionSelection? m_pinnableSelection;
    private ulong m_lockVersion;

    internal Control panel { get; }

    internal bool isSelectionLocked => m_selectionLock.target is not null;

    private Control CreatePanel()
    {
        m_lockButton.Content = m_lockIcon;
        m_lockButton.Click += (
            _,
            _
        ) => m_enqueue(ToggleSelectionLock);
        SetLockButton();
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(this, 1);
        layout.Children.Add(m_inspectorHeader);
        layout.Children.Add(this);
        return layout;
    }

    private void ToggleSelectionLock()
    {
        FinishInspectorEdit();
        if (isSelectionLocked)
        {
            ResetSelectionLock();
        }
        else if (m_pinnableSelection is { } selection)
        {
            m_selectionLock.Lock(selection);
            m_lockVersion++;
        }
        SetLockButton();
        m_requestRefresh();
    }

    private void RefreshLockButton(
        object? selected,
        SceneObjectSnapshot[] scenes
    ) {
        if (!isSelectionLocked)
        {
            m_pinnableSelection = selected switch
            {
                ShaderGraphInspectionTarget shader => new InspectionSelection([], false, shader: shader),
                AnimationInspectionTarget animation => new InspectionSelection([], false, animation: animation),
                string module when module.StartsWith(ModulesPanel.SELECTION_PREFIX, StringComparison.Ordinal)
                    => new InspectionSelection([], false, module: module),
                AssetObject or AssetFileEntry => new InspectionSelection(m_interactions.GetSelection().references, false),
                _ when scenes.Length != 0 => new InspectionSelection(scenes.Select(scene => scene.reference).ToArray(), true),
                _ => null
            };
        }
        SetLockButton();
    }

    private void SetLockButton()
    {
        m_lockButton.IsEnabled = isSelectionLocked || m_pinnableSelection is not null;
        m_lockIcon.Text = isSelectionLocked ? "\U000F033E" : "\U000F0FC6";
        string label = isSelectionLocked ? "Unlock Inspector" : "Lock Inspector";
        AutomationProperties.SetName(m_lockButton, label);
        ToolTip.SetTip(m_lockButton, label);
    }

    private (object? selected, int count, SceneObjectSnapshot[] scenes) ResolveLockedSelection(
        InspectionSelection selection,
        Func<EditorObjectReference, SceneObjectSnapshot?> findScene
    ) {
        if (selection.shader is { } shader)
        {
            return (shader, 1, []);
        }
        if (selection.animation is { } animation)
        {
            return (animation, 1, []);
        }
        if (selection.module is { } module)
        {
            return (module, 1, []);
        }
        List<SceneObjectSnapshot> scenes = [];
        List<IdentityObject> assets = [];
        foreach (EditorObjectReference reference in selection.references)
        {
            if (selection.isScene)
            {
                if (findScene(reference) is { } scene)
                {
                    scenes.Add(scene);
                }
            }
            else if (m_interactions.TryResolveIdentity(
                reference.runtimeIdentity.domainID,
                reference.persistentID,
                out IdentityObject? target
            )
                     && target is not null
            ) {
                assets.Add(target);
            }
        }
        return (assets.LastOrDefault(), assets.Count, scenes.ToArray());
    }

    private sealed record InspectionSelection(
        IReadOnlyList<EditorObjectReference> references,
        bool isScene,
        ShaderGraphInspectionTarget? shader = null,
        string? module = null,
        AnimationInspectionTarget? animation = null
    );
}

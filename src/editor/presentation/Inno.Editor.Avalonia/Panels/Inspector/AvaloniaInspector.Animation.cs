using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Animation;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Animation;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private readonly ContentControl m_animationInspector = new()
    {
        Classes = { "document-inspector-host" },
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    private readonly ContentControl m_animationAssetInspector = new()
    {
        Classes = { "document-inspector-host" },
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    private AnimationWorkspace? m_animationWorkspace;
    private TextBlock? m_animationHeaderTitle;
    private Button? m_animationApply;
    private Action? m_advanceAnimationAsset;
    private ScenePropertyObservation? m_animationPlaybackInterest;
    private AnimationAssetPreview? m_animationAssetPreview;
    private AnimationWorkspace.AnimationInspection? m_animationPresentation;
    private (Guid assetID, Guid revision, AssetPath path, AssetArtifactKey artifact)? m_animationAssetSnapshot;

    internal void AdvanceAnimationAssetInspector()
    {
        if (m_inspectorProperties.Children.Contains(m_animationAssetInspector) && m_animationAssetInspector.IsEffectivelyVisible)
        {
            m_advanceAnimationAsset?.Invoke();
        }
        else
        {
            ReleaseAnimationPlaybackInterest();
        }
    }

    internal void DisposeAnimationInspector()
    {
        ClearAnimationAssetInspector();
        m_animationInspector.Content = null;
        m_animationPresentation = null;
        m_animationWorkspace?.Dispose();
    }

    internal void UpdateAnimationInspection(
        AnimationWorkspace workspace,
        AnimationInspectionTarget? previous,
        bool publish
    ) {
        AnimationInspectionTarget? current = workspace.inspectionTarget;
        if (current is null)
        {
            if (!ReferenceEquals(workspace, m_animationWorkspace))
            {
                return;
            }
            m_animationWorkspace = null;
            ClearAnimationInspector();
            if (previous is not null && ReferenceEquals(m_interactions.selection.selectedTarget, previous))
            {
                m_interactions.SetSelection(null);
            }
        }
        else
        {
            m_animationWorkspace = workspace;
            if (workspace.inspectionContent is null)
            {
                m_animationInspector.Content = null;
                m_animationPresentation = null;
                if (m_animationHeaderTitle is not null)
                {
                    SetInspectorHeaderActions(null);
                }
                m_requestRefresh();
                return;
            }
            object? selected = m_interactions.selection.selectedTarget;
            if ((publish || (previous is not null && ReferenceEquals(selected, previous))) && !ReferenceEquals(selected, current))
            {
                m_interactions.SetSelection(current);
            }
        }
        if (m_animationInspector.Parent is not null || publish)
        {
            m_requestRefresh();
        }
    }

    private bool TryRefreshAnimation(object? selected)
    {
        if (selected is not AnimationInspectionTarget target)
        {
            ClearAnimationInspector();
            return false;
        }
        ClearAnimationAssetInspector();
        AnimationWorkspace? workspace = m_animationWorkspace;
        bool current = workspace?.inspectionTarget == target;
        string title = current ? workspace!.inspectionTitle : m_animationHeaderTitle?.Text ?? "Animation";
        if (!m_inspectorProperties.Children.Contains(m_animationInspector))
        {
            FinishInspectorEdit();
            ClearPropertyDrawers();
            m_inspectorSelection = [];
            m_typeIcons.Clear();
            m_inspectorInputs.Clear();
            m_inspectorProperties.Children.Clear();
            m_animationHeaderTitle = new EditorIconText { Text = title };
            m_animationApply = new Button
            {
                Classes = { "inspector-asset-action" },
                Content = "Apply",
                HorizontalAlignment = HorizontalAlignment.Right
            };
            m_animationApply.Click += (
                _,
                _
            ) => m_animationPresentation?.apply?.Invoke();
            m_inspectorHeader.Content = CreateInspectorTitleHeader(
                EditorIcon.Create(EditorIcon.Resolve(IconIDs.ANIMATION)),
                m_animationHeaderTitle,
                "Animation"
            );
            m_inspectorProperties.Children.Add(m_animationInspector);
        }
        else if (m_animationHeaderTitle is { } heading)
        {
            heading.Text = title;
        }
        AnimationWorkspace.AnimationInspection? presentation = null;
        if (current && !isSelectionLocked)
        {
            workspace!.ClearPinnedInspection();
            presentation = workspace.inspectionContent;
        }
        else if (isSelectionLocked)
        {
            presentation = workspace?.ResolvePinnedInspection(target);
        }
        m_animationPresentation = presentation;
        SetInspectorHeaderActions(presentation?.apply is null ? null : m_animationApply);
        if (presentation is not null)
        {
            m_animationInspector.Content = presentation.content;
        }
        else if (m_animationInspector.Content is not TextBlock)
        {
            m_animationInspector.Content = new TextBlock
            {
                Classes = { "secondary", "document-inspector" },
                Text = "Open the Animation document to inspect this selection.",
                TextWrapping = TextWrapping.Wrap
            };
        }
        return true;
    }

    private bool TryRefreshAnimationAsset(
        object? selected,
        int count
    ) {
        AssetPath path = selected switch
        {
            AssetFileEntry { isDirectory: false } file => file.assetPath,
            AssetObject asset => asset.assetPath,
            _ => default
        };
        if (count != 1 || !path.isValid
            || !Path.GetExtension(path.localPath).Equals(AnimationAsset.SOURCE_EXTENSION, StringComparison.OrdinalIgnoreCase)
            || !m_interactions.TryGetModule(out AnimationDocuments? documents) || documents is null
            || !m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
            || !assets.pipeline.TryGetInfo(path, out AssetInfo? info) || info is null || info.status == AssetImportStatus.Missing
        ) {
            ClearAnimationAssetInspector();
            return false;
        }

        try
        {
            bool editable = path.source == AssetSourceID.project && selected is not AssetFileEntry { isReadOnly: true };
            EditorDocumentContext? document = editable ? m_interactions.documents.Open(path.localPath, info.persistentID) : null;
            Guid revision = document is null ? Guid.Empty : documents.GetRevision(info.persistentID);
            AssetArtifactKey artifact = document is null ? info.lastSuccessfulArtifactKey : default;
            (Guid assetID, Guid revision, AssetPath path, AssetArtifactKey artifact) snapshot = (
                info.persistentID,
                revision,
                path,
                artifact
            );
            if (m_animationAssetSnapshot == snapshot
                && m_inspectorProperties.Children.Contains(m_animationAssetInspector)
            ) {
                return true;
            }
            AnimationAsset? asset = document is not null
                                    ? documents.Read(info.persistentID)
                                    : Inno.Assets.Assets.TryLoad(info.persistentID, out AnimationAsset? canonical) ? canonical : null;
            if (asset is null)
            {
                ClearAnimationAssetInspector();
                return false;
            }

            PrepareAnimationAssetInspector(path, editable ? "Animation" : "Animation (Read-only)");
            m_animationAssetSnapshot = snapshot;
            var preview = new AnimationAssetPreview(documents, asset, info.persistentID, m_interactions, m_resolveAssetDrag);
            m_animationAssetPreview = preview;
            var (parameters, read, _) = new AnimationParameterControls(asset.parameters).CreateEditor(
                document is not null,
                Order
            );
            var runtime = new ContentControl
            {
                Classes = { "document-inspector-host" },
                IsVisible = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var body = new StackPanel { Spacing = 8, Children = { preview, parameters, runtime } };
            m_animationAssetInspector.Content = body;
            m_inspectorProperties.Children.Add(m_animationAssetInspector);
            Button? apply = null;
            if (document is not null)
            {
                apply = new Button { Content = "Apply", Classes = { "inspector-asset-action" } };
                apply.Click += (
                    _,
                    _
                ) =>
                {
                    HashSet<AnimationParameter> values = read();
                    if (values.SetEquals(asset.parameters))
                    {
                        return;
                    }
                    var edit = new AnimationEdit { assetID = info.persistentID, revision = revision, parameters = values };
                    EditorActionRequest request = m_interactions.CreateRequest("animation/edit", edit);
                    m_enqueue(() =>
                    {
                        if (m_animationAssetSnapshot == snapshot)
                        {
                            m_execute(request, null);
                        }
                    });
                };
                SetInspectorHeaderActions(apply);
            }

            (EditorObjectReference reference, Guid playbackID)? shownPlayback = null;
            AnimationPlaybackView? playback = null;
            Action<AnimationPlaybackView?, bool>? update = null;
            m_advanceAnimationAsset = Advance;
            Advance();

            InspectorCollectionOrder Order(string title)
                => new(collectionOrders, $"asset/{snapshot.assetID:N}/animation-parameters/{title}");

            void Advance()
            {
                bool play = m_interactions.TryGetModule(out IEditorPlayMode? mode) && mode?.isPlaying == true;
                parameters.IsVisible = !play;
                runtime.IsVisible = play;
                if (apply is not null)
                {
                    apply.IsVisible = !play;
                }
                playback = null;
                if (play && m_animationAssetInspector.IsEffectivelyVisible
                    && m_interactions.TryGetModule(out SceneQueries? queries) && queries is not null
                ) {
                    m_animationPlaybackInterest ??= queries.ObserveProperties();
                    playback = documents.FindSelectedPlayback(m_context, snapshot.assetID, m_animationPlaybackInterest);
                }
                else
                {
                    ReleaseAnimationPlaybackInterest();
                }
                preview.Advance(play, playback);
                if (!play)
                {
                    runtime.Content = null;
                    shownPlayback = null;
                    update = null;
                    return;
                }
                (EditorObjectReference, Guid)? key = playback is { } sample ? (sample.reference, sample.status.playbackID) : null;
                if (runtime.Content is null || shownPlayback != key)
                {
                    shownPlayback = key;
                    if (playback is { } current)
                    {
                        var (liveParameters, _, refresh) = new AnimationParameterControls(current.parameters).CreateEditor(
                            false,
                            Order,
                            WriteParameter
                        );
                        runtime.Content = liveParameters;
                        update = refresh;
                    }
                    else
                    {
                        runtime.Content = InspectorLabel("Select an object with one active playback of this animation.");
                        update = null;
                    }
                }
                update?.Invoke(playback, mode?.isPaused == true);
            }

            void WriteParameter(AnimationParameter value)
            {
                if (playback is not { } sample || sample.CreateEdit(value) is not { } edit)
                {
                    return;
                }
                m_enqueue(() =>
                {
                    if (m_animationAssetSnapshot == snapshot && shownPlayback == (sample.reference, sample.status.playbackID))
                    {
                        m_execute(m_interactions.CreateRequest("animation/set-playback-parameter", edit, [sample.reference]), null);
                    }
                });
            }
        }
        catch (Exception error) when (
            error is IOException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException
        )
        {
            PrepareAnimationAssetInspector(path, "Animation");
            m_inspectorProperties.Children.Add(InspectorLabel(error.Message));
        }
        return true;
    }

    private void PrepareAnimationAssetInspector(
        AssetPath path,
        string kind
    ) {
        FinishInspectorEdit();
        ClearPropertyDrawers();
        m_inspectorSelection = [];
        m_typeIcons.Clear();
        m_inspectorInputs.Clear();
        m_inspectorProperties.Children.Clear();
        ClearAnimationAssetInspector();
        m_inspectorHeader.Content = CreateInspectorAssetHeader(path, kind);
    }

    private void ClearAnimationAssetInspector()
    {
        m_animationAssetPreview?.Dispose();
        m_animationAssetPreview = null;
        m_animationAssetInspector.Content = null;
        m_animationAssetSnapshot = null;
        m_advanceAnimationAsset = null;
        ReleaseAnimationPlaybackInterest();
    }

    private void ReleaseAnimationPlaybackInterest()
    {
        m_animationPlaybackInterest?.Dispose();
        m_animationPlaybackInterest = null;
    }

    private void ClearAnimationInspector()
    {
        m_animationInspector.Content = null;
        m_animationPresentation = null;
        m_animationApply = null;
        if (m_animationHeaderTitle is not null)
        {
            SetInspectorHeaderActions(null);
        }
        m_animationHeaderTitle = null;
        m_animationWorkspace?.ClearPinnedInspection();
    }
}

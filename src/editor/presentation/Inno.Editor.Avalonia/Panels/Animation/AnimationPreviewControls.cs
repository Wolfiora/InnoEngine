using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Animation;
using Inno.Editor.Animation;

namespace Inno.Editor.Avalonia;

internal sealed class AnimationPreviewControls
{
    private readonly AvaloniaInspectorControls m_inspectorControls = new();

    internal Control CreateSection(
        Control? transport,
        Control? preview,
        Control? options = null
    ) {
        var frame = new Border
        {
            Classes = { "document-inspector-preview" },
            MinHeight = 136,
            Child = preview ?? EmptyPreview()
        };
        var body = new StackPanel { Classes = { "document-inspector-section" }, Children = { frame } };
        if (options is not null)
        {
            body.Children.Add(options);
        }
        return m_inspectorControls.CreateInspectorSection("Preview", body, headerAction: transport);
    }

    internal Control CreateTracks(
        IEnumerable<AnimationMotion> motions,
        IEnumerable<AnimationTrackEditor> editors,
        Func<AnimationTrackEditor, Control> create
    ) {
        HashSet<string> bindings = motions.SelectMany(static motion => motion.extensionTracks)
            .Select(static track => track.bindingId)
            .ToHashSet(StringComparer.Ordinal);
        var surface = new StackPanel { Spacing = 8 };
        foreach (AnimationTrackEditor editor in editors)
        {
            if (bindings.Contains(editor.bindingID))
            {
                surface.Children.Add(create(editor));
            }
        }
        return surface.Children.Count > 0 ? surface : EmptyPreview();
    }

    internal Button PlaybackToggle(
        Func<bool> isPlaying,
        Action play,
        Action stop
    ) {
        var button = new Button { MinWidth = 52 };
        button.Click += (
            _,
            _
        ) =>
        {
            if (isPlaying())
            {
                stop();
            }
            else
            {
                play();
            }
            UpdatePlaybackToggle(button, isPlaying());
        };
        UpdatePlaybackToggle(button, isPlaying());
        return button;
    }

    internal void UpdatePlaybackToggle(
        Button button,
        bool isPlaying
    ) {
        string text = isPlaying ? "Stop" : "Play";
        if (!Equals(button.Content, text))
        {
            button.Content = text;
        }
    }

    private Control EmptyPreview()
        => new Border
    {
        Padding = new Thickness(12),
        Child = new TextBlock
        {
            Text = "No visual tracks to preview",
            Classes = { "secondary" },
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        }
    };
}

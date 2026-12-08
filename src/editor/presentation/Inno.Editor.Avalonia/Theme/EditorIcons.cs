using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Editor.Annotations;

namespace Inno.Editor.Avalonia;

internal static class EditorIcons
{
    /// <summary>
    /// The InnoEngine brand glyph.
    /// </summary>
    public const string C_INNO = "\ue000";

    /// <summary>
    /// The downward disclosure glyph.
    /// </summary>
    public const string C_CHEVRON_DOWN = "\uf078";

    /// <summary>
    /// The save glyph.
    /// </summary>
    public const string C_SAVE = "\uf0c7";

    /// <summary>
    /// The undo glyph.
    /// </summary>
    public const string C_UNDO = "\uf2ea";

    /// <summary>
    /// The redo glyph.
    /// </summary>
    public const string C_REDO = "\uf2f9";

    /// <summary>
    /// The play glyph.
    /// </summary>
    public const string C_PLAY = "\uf04b";

    /// <summary>
    /// The pause glyph.
    /// </summary>
    public const string C_PAUSE = "\uf04c";

    /// <summary>
    /// The single-frame step glyph.
    /// </summary>
    public const string C_STEP_FORWARD = "\uf051";

    /// <summary>
    /// The stop glyph.
    /// </summary>
    public const string C_STOP = "\uf04d";

    /// <summary>
    /// The Hierarchy panel glyph.
    /// </summary>
    public const string C_HIERARCHY = "\uf0e8";

    /// <summary>
    /// The Inspector panel glyph.
    /// </summary>
    public const string C_INSPECTOR = "\uf1de";

    /// <summary>
    /// The folder glyph.
    /// </summary>
    public const string C_FOLDER = "\uf07b";

    /// <summary>
    /// The Console panel glyph.
    /// </summary>
    public const string C_CONSOLE = "\uf120";

    /// <summary>
    /// The Stats panel glyph.
    /// </summary>
    public const string C_STATS = "\uf201";

    /// <summary>
    /// The Scene glyph.
    /// </summary>
    public const string C_SCENE = "\uf1b3";

    /// <summary>
    /// The Game panel glyph.
    /// </summary>
    public const string C_GAMEPAD = "\uf11b";

    /// <summary>
    /// The GameObject glyph.
    /// </summary>
    public const string C_OBJECT = "\uf1b2";

    internal const string C_FILE = "\uf15b";
    internal const string C_TRANSFORM = "\uf047";
    internal const string C_SHADER = "\uf542";
    internal const string C_COMPONENT = "\uf12e";
    internal const string C_MORE = "\uf142";
    internal const string C_BUG = "\uf188";
    internal const string C_CIRCLE_INFO = "\uf05a";
    internal const string C_TRIANGLE_EXCLAMATION = "\uf071";
    internal const string C_CIRCLE_XMARK = "\uf057";
    internal const string C_SKULL_CROSSBONES = "\uf714";
    internal const string C_IMAGE = "\uf03e";
    internal const string C_MATERIAL = "\uf5fd";
    internal const string C_CODE_FILE = "\uf1c9";

    /// <summary>
    /// The forward chevron shared by navigation buttons and submenus.
    /// </summary>
    public static readonly Geometry FORWARD_CHEVRON = Geometry.Parse("M 6 4 L 10 8 L 6 12");

    private static readonly IReadOnlyList<EditorIcon> BUILT_IN_ICONS = Array.AsReadOnly<EditorIcon>([
        new EditorIcon(IconIDs.C_FILE, "File", C_FILE),
        new EditorIcon(IconIDs.C_SCENE, "Scene", C_SCENE),
        new EditorIcon(IconIDs.C_SHADER, "Shader", C_SHADER),
        new EditorIcon(IconIDs.C_IMAGE, "Image", C_IMAGE),
        new EditorIcon(IconIDs.C_MATERIAL, "Material", C_MATERIAL),
        new EditorIcon(IconIDs.C_OBJECT, "Object", C_OBJECT),
        new EditorIcon(IconIDs.C_CODE, "Code", C_CODE_FILE),
        new EditorIcon(IconIDs.C_COMPONENT, "Component", C_COMPONENT),
        new EditorIcon(IconIDs.C_TRANSFORM, "Transform", C_TRANSFORM),
        new EditorIcon(IconIDs.C_AUDIO, "Audio", "\uf028"),
        new EditorIcon(IconIDs.C_CAMERA, "Camera", "\uf030"),
        new EditorIcon(IconIDs.C_LIGHT, "Light", "\uf0eb"),
        new EditorIcon(IconIDs.C_ANIMATION, "Animation", "\uf008"),
        new EditorIcon(IconIDs.C_FONT, "Font", "\uf031"),
        new EditorIcon(IconIDs.C_VIDEO, "Video", "\uf03d"),
        new EditorIcon(IconIDs.C_ARCHIVE, "Archive", "\uf187"),
        new EditorIcon(IconIDs.C_DATA, "Data", "\uf1c0")
    ]);

    private static readonly Dictionary<string, EditorIcon> ICONS_BY_ID = BUILT_IN_ICONS
        .ToDictionary(static icon => icon.id, StringComparer.Ordinal);

    internal static IReadOnlyList<EditorIcon> builtInIcons => BUILT_IN_ICONS;

    internal static EditorIcon Resolve(
        string? id,
        string fallbackID = IconIDs.C_FILE
    ) => id is not null && ICONS_BY_ID.TryGetValue(id, out EditorIcon icon) ? icon : ICONS_BY_ID[fallbackID];

    internal static TextBlock Create(string glyph) => new() { Text = glyph, Classes = { "editor-glyph" } };

    internal static TextBlock Create(EditorIcon icon)
    {
        TextBlock text = Create(icon.glyph);
        SetGlyph(text, icon);
        return text;
    }

    internal static void SetGlyph(
        TextBlock text,
        EditorIcon icon
    ) {
        text.Text = icon.glyph;
        if (icon.font is { } font)
        {
            text.FontFamily = font;
        }
        else
        {
            text.ClearValue(TextBlock.FontFamilyProperty);
        }
    }

    internal static Grid Label(
        string glyph,
        string label
    ) => Label(new EditorIcon(string.Empty, label, glyph), label);

    internal static Grid Label(
        EditorIcon icon,
        string label
    ) => Label(icon, label, out _);

    internal static Grid Label(
        EditorIcon icon,
        string label,
        out TextBlock glyph
    ) {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Classes = { "editor-icon-label" } };
        var text = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(text, 1);
        glyph = Create(icon);
        row.Children.Add(glyph);
        row.Children.Add(text);
        return row;
    }
}

internal readonly record struct EditorIcon(
    string id,
    string label,
    string glyph,
    FontFamily? font = null
);

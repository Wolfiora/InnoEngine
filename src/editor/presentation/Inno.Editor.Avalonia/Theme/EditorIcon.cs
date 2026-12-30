using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Editor.Annotations;

namespace Inno.Editor.Avalonia;

internal readonly record struct EditorIcon(
    string id,
    string label,
    string glyph,
    FontFamily? font = null
) {
    /// <summary>
    /// The InnoEngine brand glyph.
    /// </summary>
    public const string INNO = "\ue000";

    /// <summary>
    /// The downward disclosure glyph.
    /// </summary>
    public const string CHEVRON_DOWN = "\uf078";

    /// <summary>
    /// The save glyph.
    /// </summary>
    public const string SAVE = "\uf0c7";

    /// <summary>
    /// The undo glyph.
    /// </summary>
    public const string UNDO = "\uf2ea";

    /// <summary>
    /// The redo glyph.
    /// </summary>
    public const string REDO = "\uf2f9";

    /// <summary>
    /// The play glyph.
    /// </summary>
    public const string PLAY = "\uf04b";

    /// <summary>
    /// The pause glyph.
    /// </summary>
    public const string PAUSE = "\uf04c";

    /// <summary>
    /// The single-frame step glyph.
    /// </summary>
    public const string STEP_FORWARD = "\uf051";

    /// <summary>
    /// The stop glyph.
    /// </summary>
    public const string STOP = "\uf04d";

    /// <summary>
    /// The Hierarchy panel glyph.
    /// </summary>
    public const string HIERARCHY = "\uf0e8";

    /// <summary>
    /// The Inspector panel glyph.
    /// </summary>
    public const string INSPECTOR = "\uf1de";

    /// <summary>
    /// The folder glyph.
    /// </summary>
    public const string FOLDER = "\uf07b";

    /// <summary>
    /// The Console panel glyph.
    /// </summary>
    public const string CONSOLE = "\uf120";

    /// <summary>
    /// The Stats panel glyph.
    /// </summary>
    public const string STATS = "\uf201";

    /// <summary>
    /// The Scene glyph.
    /// </summary>
    public const string SCENE = "\uf1b3";

    /// <summary>
    /// The Game panel glyph.
    /// </summary>
    public const string GAMEPAD = "\uf11b";

    /// <summary>
    /// The GameObject glyph.
    /// </summary>
    public const string OBJECT = "\uf1b2";

    /// <summary>
    /// The left navigation glyph.
    /// </summary>
    public const string CHEVRON_LEFT = "\uf053";

    /// <summary>
    /// The window close glyph.
    /// </summary>
    public const string CLOSE = "\uf00d";

    /// <summary>
    /// The window minimize glyph.
    /// </summary>
    public const string MINIMIZE = "\uf2d1";

    internal const string MAXIMIZE = "\uf2d0";
    internal const string RESTORE = "\uf2d2";
    internal const string CHEVRON_RIGHT = "\uf054";
    internal const string NEW_FOLDER = "\uf65e";
    internal const string PLUS = "\uf067";
    internal const string MINUS = "\uf068";
    internal const string GRIP = "\uf58e";
    internal const string FILE = "\uf15b";
    internal const string FOLDER_OPEN = "\uf07c";
    internal const string TRANSFORM = "\uf047";
    internal const string SHADER = "\uf542";
    internal const string COMPONENT = "\uf12e";
    internal const string MORE = "\uf142";
    internal const string BUG = "\uf188";
    internal const string CIRCLE_INFO = "\uf05a";
    internal const string TRIANGLE_EXCLAMATION = "\uf071";
    internal const string CIRCLE_XMARK = "\uf057";
    internal const string SKULL_CROSSBONES = "\uf714";
    internal const string IMAGE = "\uf03e";
    internal const string MATERIAL = "\uf5fd";
    internal const string CODE_FILE = "\uf1c9";

    private static readonly IReadOnlyList<EditorIcon> BUILT_IN_ICONS = Array.AsReadOnly<EditorIcon>([
        new EditorIcon(IconIDs.FILE, "File", FILE),
        new EditorIcon(IconIDs.SCENE, "Scene", SCENE),
        new EditorIcon(IconIDs.SHADER, "Shader", SHADER),
        new EditorIcon(IconIDs.IMAGE, "Image", IMAGE),
        new EditorIcon(IconIDs.MATERIAL, "Material", MATERIAL),
        new EditorIcon(IconIDs.OBJECT, "Object", OBJECT),
        new EditorIcon(IconIDs.CODE, "Code", CODE_FILE),
        new EditorIcon(IconIDs.CODE_EDITOR, "Code Editor", "\uf573"),
        new EditorIcon(IconIDs.COMPONENT, "Component", COMPONENT),
        new EditorIcon(IconIDs.TRANSFORM, "Transform", TRANSFORM),
        new EditorIcon(IconIDs.AUDIO, "Audio", "\uf028"),
        new EditorIcon(IconIDs.CAMERA, "Camera", "\uf030"),
        new EditorIcon(IconIDs.LIGHT, "Light", "\uf0eb"),
        new EditorIcon(IconIDs.ANIMATION, "Animation", "\uf008"),
        new EditorIcon(IconIDs.FONT, "Font", "\uf031"),
        new EditorIcon(IconIDs.VIDEO, "Video", "\uf03d"),
        new EditorIcon(IconIDs.ARCHIVE, "Archive", "\uf187"),
        new EditorIcon(IconIDs.DATA, "Data", "\uf1c0"),
        new EditorIcon(IconIDs.FOLDER, "Folder", FOLDER),
        new EditorIcon(IconIDs.PREFAB, "Prefab", "\uf49e"),
        new EditorIcon(IconIDs.SYSTEM, "System", "\uf085"),
        new EditorIcon(IconIDs.GEOMETRY, "Geometry", "\uf5ee"),
        new EditorIcon(IconIDs.TEXTURE, "Texture", "\uf009"),
        new EditorIcon(IconIDs.SPRITE, "Sprite", "\uf1c5"),
        new EditorIcon(IconIDs.SPRITE_ATLAS, "Sprite Atlas", "\uf302"),
        new EditorIcon(IconIDs.TILEMAP, "Tilemap", "\uf84c"),
        new EditorIcon(IconIDs.SHADER_FUNCTION, "Shader Function", "\uf121"),
        new EditorIcon(IconIDs.RENDER_PIPELINE, "Render Pipeline", "\uf0e8"),
        new EditorIcon(IconIDs.RENDER_TARGET, "Render Target", "\uf140"),
        new EditorIcon(IconIDs.POST_PROCESSING, "Post-Processing", "\uf0d0"),
        new EditorIcon(IconIDs.PARTICLES, "Particles", "\uf72b"),
        new EditorIcon(IconIDs.UI_DOCUMENT, "UI Document", "\uf108"),
        new EditorIcon(IconIDs.CANVAS, "Canvas", "\uf5cb"),
        new EditorIcon(IconIDs.BUTTON, "Button", "\uf152"),
        new EditorIcon(IconIDs.CURSOR, "Cursor", "\uf245"),
        new EditorIcon(IconIDs.AUDIO_MIXER, "Audio Mixer", "\uf1de"),
        new EditorIcon(IconIDs.MICROPHONE, "Microphone", "\uf130"),
        new EditorIcon(IconIDs.MUSIC, "Music", "\uf001"),
        new EditorIcon(IconIDs.ANIMATION_CLIP, "Animation Clip", "\uf144"),
        new EditorIcon(IconIDs.BONE, "Bone", "\uf5d7"),
        new EditorIcon(IconIDs.PHYSICS, "Physics", "\uf24e"),
        new EditorIcon(IconIDs.COLLIDER, "Collider", "\uf546"),
        new EditorIcon(IconIDs.RIGID_BODY, "Rigid Body", "\uf496"),
        new EditorIcon(IconIDs.JOINT, "Joint", "\uf0c1"),
        new EditorIcon(IconIDs.TRIGGER, "Trigger", "\uf0e7"),
        new EditorIcon(IconIDs.TERRAIN, "Terrain", "\uf6fc"),
        new EditorIcon(IconIDs.NAVIGATION, "Navigation", "\uf14e"),
        new EditorIcon(IconIDs.WAYPOINT, "Waypoint", "\uf3c5"),
        new EditorIcon(IconIDs.GRID, "Grid", "\uf00a"),
        new EditorIcon(IconIDs.LAYER, "Layer", "\uf5fd"),
        new EditorIcon(IconIDs.INPUT, "Input", "\uf11c"),
        new EditorIcon(IconIDs.GAMEPAD, "Gamepad", GAMEPAD),
        new EditorIcon(IconIDs.SCRIPT, "Script", CODE_FILE),
        new EditorIcon(IconIDs.SCRIPT_ASSEMBLY, "Script Assembly", "\uf247"),
        new EditorIcon(IconIDs.TEXT, "Text", "\uf15c"),
        new EditorIcon(IconIDs.BINARY, "Binary", "\uf0a0"),
        new EditorIcon(IconIDs.PACKAGE, "Package", "\uf466"),
        new EditorIcon(IconIDs.SETTINGS, "Settings", "\uf013"),
        new EditorIcon(IconIDs.BUILD, "Build", "\uf0ad"),
        new EditorIcon(IconIDs.PLUGIN, "Plugin", "\uf1e6"),
        new EditorIcon(IconIDs.HIERARCHY, "Hierarchy", HIERARCHY),
        new EditorIcon(IconIDs.INSPECTOR, "Inspector", INSPECTOR),
        new EditorIcon(IconIDs.STATISTICS, "Statistics", STATS),
        new EditorIcon(IconIDs.INNO, "InnoEngine", INNO),
        new EditorIcon(IconIDs.GRAPH, "Graph", "\uf126"),
        new EditorIcon(IconIDs.CONSOLE, "Console", CONSOLE),
        new EditorIcon(IconIDs.PROFILER, "Profiler", "\uf625"),
        new EditorIcon(IconIDs.DEBUG, "Debug", BUG),
        new EditorIcon(IconIDs.INFO, "Info", CIRCLE_INFO),
        new EditorIcon(IconIDs.WARNING, "Warning", TRIANGLE_EXCLAMATION),
        new EditorIcon(IconIDs.ERROR, "Error", CIRCLE_XMARK),
        new EditorIcon(IconIDs.PLAY, "Play", PLAY),
        new EditorIcon(IconIDs.PAUSE, "Pause", PAUSE),
        new EditorIcon(IconIDs.STOP, "Stop", STOP),
        new EditorIcon(IconIDs.SAVE, "Save", SAVE),
        new EditorIcon(IconIDs.UNDO, "Undo", UNDO),
        new EditorIcon(IconIDs.REDO, "Redo", REDO)
    ]);

    private static readonly Dictionary<string, EditorIcon> ICONS_BY_ID = BUILT_IN_ICONS
        .ToDictionary(static icon => icon.id, StringComparer.Ordinal);

    internal static bool IsBuiltIn(string id) => ICONS_BY_ID.ContainsKey(id);

    internal static EditorIcon Resolve(
        string? id,
        string fallbackID = IconIDs.FILE
    ) => id is not null && ICONS_BY_ID.TryGetValue(id, out EditorIcon icon) ? icon : ICONS_BY_ID[fallbackID];

    internal static TextBlock Create(string glyph) => Create(new EditorIcon(string.Empty, string.Empty, glyph));

    internal static TextBlock Create(EditorIcon icon)
    {
        var text = new TextBlock { Classes = { "editor-glyph" } };
        SetGlyph(text, icon);
        return text;
    }

    internal static void SetGlyph(
        TextBlock text,
        EditorIcon icon
    ) {
        text.Text = icon.glyph;
        text.Classes.Set("engine-brand", icon.font is null && icon.glyph == INNO);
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
    ) => Label(icon, label, out glyph, out _);

    internal static Grid Label(
        EditorIcon icon,
        string label,
        out TextBlock glyph,
        out TextBlock text
    ) {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Classes = { "editor-icon-label" } };
        text = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(text, 1);
        glyph = Create(icon);
        row.Children.Add(glyph);
        row.Children.Add(text);
        return row;
    }
}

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
    public const string CHEVRON_DOWN = "\U000F0140";

    /// <summary>
    /// The save glyph.
    /// </summary>
    public const string SAVE = "\U000F0193";

    /// <summary>
    /// The undo glyph.
    /// </summary>
    public const string UNDO = "\U000F054C";

    /// <summary>
    /// The redo glyph.
    /// </summary>
    public const string REDO = "\U000F044E";

    /// <summary>
    /// The play glyph.
    /// </summary>
    public const string PLAY = "\U000F040A";

    /// <summary>
    /// The pause glyph.
    /// </summary>
    public const string PAUSE = "\U000F03E4";

    /// <summary>
    /// The single-frame step glyph.
    /// </summary>
    public const string STEP_FORWARD = "\U000F04D7";

    /// <summary>
    /// The stop glyph.
    /// </summary>
    public const string STOP = "\U000F04DB";

    /// <summary>
    /// The Hierarchy panel glyph.
    /// </summary>
    public const string HIERARCHY = "\U000F0645";

    /// <summary>
    /// The Inspector panel glyph.
    /// </summary>
    public const string INSPECTOR = "\U000F062E";

    /// <summary>
    /// The folder glyph.
    /// </summary>
    public const string FOLDER = "\U000F024B";

    /// <summary>
    /// The Console panel glyph.
    /// </summary>
    public const string CONSOLE = "\U000F018D";

    /// <summary>
    /// The Stats panel glyph.
    /// </summary>
    public const string STATS = "\U000F0128";

    /// <summary>
    /// The Scene glyph.
    /// </summary>
    public const string SCENE = "\U000F0F58";

    /// <summary>
    /// The Game panel glyph.
    /// </summary>
    public const string GAMEPAD = "\U000F0297";

    /// <summary>
    /// The GameObject glyph.
    /// </summary>
    public const string OBJECT = "\U000F01A6";

    /// <summary>
    /// The left navigation glyph.
    /// </summary>
    public const string CHEVRON_LEFT = "\U000F0141";

    /// <summary>
    /// The window close glyph.
    /// </summary>
    public const string CLOSE = "\U000F0156";

    /// <summary>
    /// The window minimize glyph.
    /// </summary>
    public const string MINIMIZE = "\U000F05B0";

    internal const string MAXIMIZE = "\U000F05AF";
    internal const string RESTORE = "\U000F05B2";
    internal const string CHEVRON_RIGHT = "\U000F0142";
    internal const string NEW_FOLDER = "\U000F0257";
    internal const string PLUS = "\U000F0415";
    internal const string MINUS = "\U000F0374";
    internal const string GRIP = "\U000F01DD";
    internal const string FILE = "\U000F0214";
    internal const string FOLDER_OPEN = "\U000F0770";
    internal const string SCENE_VIEW_ID = "inno:scene-view";
    internal const string GAME_VIEW_ID = "inno:game-view";
    internal const string TRANSFORM = "\U000F0D49";
    internal const string SHADER = "\U000F1049";
    internal const string COMPONENT = "\U000F0431";
    internal const string MORE = "\U000F01D9";
    internal const string BUG = "\U000F00E4";
    internal const string CIRCLE_INFO = "\U000F02FC";
    internal const string TRIANGLE_EXCLAMATION = "\U000F0026";
    internal const string CIRCLE_XMARK = "\U000F0159";
    internal const string SKULL_CROSSBONES = "\U000F0BC6";
    internal const string IMAGE = "\U000F02E9";
    internal const string MATERIAL = "\U000F1954";
    internal const string CODE_FILE = "\U000F022E";

    private static readonly IReadOnlyList<EditorIcon> BUILT_IN_ICONS = Array.AsReadOnly<EditorIcon>([
        new EditorIcon(IconIDs.FILE, "File", FILE),
        new EditorIcon(IconIDs.SCENE, "Scene", SCENE),
        new EditorIcon(SCENE_VIEW_ID, "Scene View", "\U000F18D9"),
        new EditorIcon(GAME_VIEW_ID, "Game View", "\U000F0ECF"),
        new EditorIcon(IconIDs.SHADER, "Shader", SHADER),
        new EditorIcon(IconIDs.IMAGE, "Image", IMAGE),
        new EditorIcon(IconIDs.MATERIAL, "Material", MATERIAL),
        new EditorIcon(IconIDs.OBJECT, "Object", OBJECT),
        new EditorIcon(IconIDs.CODE, "Code", CODE_FILE),
        new EditorIcon(IconIDs.CODE_EDITOR, "Code Editor", "\U000F10F7"),
        new EditorIcon(IconIDs.COMPONENT, "Component", COMPONENT),
        new EditorIcon(IconIDs.TRANSFORM, "Transform", TRANSFORM),
        new EditorIcon(IconIDs.AUDIO, "Audio", "\U000F057E"),
        new EditorIcon(IconIDs.CAMERA, "Camera", "\U000F0567"),
        new EditorIcon(IconIDs.LIGHT, "Light", "\U000F06E8"),
        new EditorIcon(IconIDs.ANIMATION, "Animation", "\U000F093A"),
        new EditorIcon(IconIDs.FONT, "Font", "\U000F06D6"),
        new EditorIcon(IconIDs.VIDEO, "Video", "\U000F0381"),
        new EditorIcon(IconIDs.ARCHIVE, "Archive", "\U000F003C"),
        new EditorIcon(IconIDs.DATA, "Data", "\U000F01BC"),
        new EditorIcon(IconIDs.FOLDER, "Folder", FOLDER),
        new EditorIcon(IconIDs.PREFAB, "Prefab", "\U000F03D7"),
        new EditorIcon(IconIDs.SYSTEM, "System", "\U000F0493"),
        new EditorIcon(IconIDs.GEOMETRY, "Geometry", "\U000F0831"),
        new EditorIcon(IconIDs.TEXTURE, "Texture", "\U000F0FE6"),
        new EditorIcon(IconIDs.SPRITE, "Sprite", "\U000F02F5"),
        new EditorIcon(IconIDs.SPRITE_ATLAS, "Sprite Atlas", "\U000F02F9"),
        new EditorIcon(IconIDs.TILEMAP, "Tilemap", "\U000F0570"),
        new EditorIcon(IconIDs.SHADER_FUNCTION, "Shader Function", "\U000F0871"),
        new EditorIcon(IconIDs.RENDER_PIPELINE, "Render Pipeline", "\U000F11DF"),
        new EditorIcon(IconIDs.RENDER_TARGET, "Render Target", "\U000F04FE"),
        new EditorIcon(IconIDs.POST_PROCESSING, "Post-Processing", "\U000F0068"),
        new EditorIcon(IconIDs.PARTICLES, "Particles", "\U000F00B5"),
        new EditorIcon(IconIDs.UI_DOCUMENT, "UI Document", "\U000F0A07"),
        new EditorIcon(IconIDs.CANVAS, "Canvas", "\U000F1B9A"),
        new EditorIcon(IconIDs.BUTTON, "Button", "\U000F12A8"),
        new EditorIcon(IconIDs.CURSOR, "Cursor", "\U000F01C0"),
        new EditorIcon(IconIDs.AUDIO_MIXER, "Audio Mixer", "\U000F066A"),
        new EditorIcon(IconIDs.MICROPHONE, "Microphone", "\U000F036C"),
        new EditorIcon(IconIDs.MUSIC, "Music", "\U000F0387"),
        new EditorIcon(IconIDs.ANIMATION_CLIP, "Animation Clip", "\U000F127A"),
        new EditorIcon(IconIDs.BONE, "Bone", "\U000F00B9"),
        new EditorIcon(IconIDs.PHYSICS, "Physics", "\U000F0768"),
        new EditorIcon(IconIDs.COLLIDER, "Collider", "\U000F0B84"),
        new EditorIcon(IconIDs.RIGID_BODY, "Rigid Body", "\U000F05A1"),
        new EditorIcon(IconIDs.JOINT, "Joint", "\U000F0339"),
        new EditorIcon(IconIDs.TRIGGER, "Trigger", "\U000F140B"),
        new EditorIcon(IconIDs.TERRAIN, "Terrain", "\U000F0509"),
        new EditorIcon(IconIDs.NAVIGATION, "Navigation", "\U000F018B"),
        new EditorIcon(IconIDs.WAYPOINT, "Waypoint", "\U000F034E"),
        new EditorIcon(IconIDs.GRID, "Grid", "\U000F02C1"),
        new EditorIcon(IconIDs.LAYER, "Layer", "\U000F0328"),
        new EditorIcon(IconIDs.INPUT, "Input", "\U000F030C"),
        new EditorIcon(IconIDs.GAMEPAD, "Gamepad", GAMEPAD),
        new EditorIcon(IconIDs.SCRIPT, "Script", CODE_FILE),
        new EditorIcon(IconIDs.SCRIPT_ASSEMBLY, "Script Assembly", "\U000F107B"),
        new EditorIcon(IconIDs.TEXT, "Text", "\U000F0219"),
        new EditorIcon(IconIDs.BINARY, "Binary", "\U000F03A0"),
        new EditorIcon(IconIDs.PACKAGE, "Package", "\U000F03D3"),
        new EditorIcon(IconIDs.SETTINGS, "Settings", "\U000F0494"),
        new EditorIcon(IconIDs.BUILD, "Build", "\U000F05B7"),
        new EditorIcon(IconIDs.PLUGIN, "Plugin", "\U000F06A5"),
        new EditorIcon(IconIDs.HIERARCHY, "Hierarchy", HIERARCHY),
        new EditorIcon(IconIDs.INSPECTOR, "Inspector", INSPECTOR),
        new EditorIcon(IconIDs.STATISTICS, "Statistics", STATS),
        new EditorIcon(IconIDs.INNO, "InnoEngine", INNO),
        new EditorIcon(IconIDs.GRAPH, "Graph", "\U000F04AA"),
        new EditorIcon(IconIDs.CONSOLE, "Console", CONSOLE),
        new EditorIcon(IconIDs.PROFILER, "Profiler", "\U000F0430"),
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
        text = new EditorIconText { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(text, 1);
        glyph = Create(icon);
        row.Children.Add(glyph);
        row.Children.Add(text);
        return row;
    }
}

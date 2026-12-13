using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Editor.Annotations;

namespace Inno.Editor.Avalonia;

internal readonly struct EditorIcons
{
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

    internal bool IsBuiltIn(string id) => Find(id).HasValue;

    internal EditorIcon Resolve(
        string? id,
        string fallbackID = IconIDs.FILE
    ) => Find(id) ?? Find(fallbackID) ?? throw new KeyNotFoundException(fallbackID);

    internal TextBlock Create(string glyph) => new() { Text = glyph, Classes = { "editor-glyph" } };

    internal TextBlock Create(EditorIcon icon)
    {
        TextBlock text = Create(icon.glyph);
        SetGlyph(text, icon);
        return text;
    }

    internal void SetGlyph(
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

    internal Grid Label(
        string glyph,
        string label
    ) => Label(new EditorIcon(string.Empty, label, glyph), label);

    internal Grid Label(
        EditorIcon icon,
        string label
    ) => Label(icon, label, out _);

    internal Grid Label(
        EditorIcon icon,
        string label,
        out TextBlock glyph
    ) => Label(icon, label, out glyph, out _);

    internal Grid Label(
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

    private EditorIcon? Find(string? id)
        => id switch
    {
        IconIDs.FILE => new EditorIcon(IconIDs.FILE, "File", FILE),
        IconIDs.SCENE => new EditorIcon(IconIDs.SCENE, "Scene", SCENE),
        IconIDs.SHADER => new EditorIcon(IconIDs.SHADER, "Shader", SHADER),
        IconIDs.IMAGE => new EditorIcon(IconIDs.IMAGE, "Image", IMAGE),
        IconIDs.MATERIAL => new EditorIcon(IconIDs.MATERIAL, "Material", MATERIAL),
        IconIDs.OBJECT => new EditorIcon(IconIDs.OBJECT, "Object", OBJECT),
        IconIDs.CODE => new EditorIcon(IconIDs.CODE, "Code", CODE_FILE),
        IconIDs.CODE_EDITOR => new EditorIcon(IconIDs.CODE_EDITOR, "Code Editor", "\uf573"),
        IconIDs.COMPONENT => new EditorIcon(IconIDs.COMPONENT, "Component", COMPONENT),
        IconIDs.TRANSFORM => new EditorIcon(IconIDs.TRANSFORM, "Transform", TRANSFORM),
        IconIDs.AUDIO => new EditorIcon(IconIDs.AUDIO, "Audio", "\uf028"),
        IconIDs.CAMERA => new EditorIcon(IconIDs.CAMERA, "Camera", "\uf030"),
        IconIDs.LIGHT => new EditorIcon(IconIDs.LIGHT, "Light", "\uf0eb"),
        IconIDs.ANIMATION => new EditorIcon(IconIDs.ANIMATION, "Animation", "\uf008"),
        IconIDs.FONT => new EditorIcon(IconIDs.FONT, "Font", "\uf031"),
        IconIDs.VIDEO => new EditorIcon(IconIDs.VIDEO, "Video", "\uf03d"),
        IconIDs.ARCHIVE => new EditorIcon(IconIDs.ARCHIVE, "Archive", "\uf187"),
        IconIDs.DATA => new EditorIcon(IconIDs.DATA, "Data", "\uf1c0"),
        IconIDs.FOLDER => new EditorIcon(IconIDs.FOLDER, "Folder", FOLDER),
        IconIDs.PREFAB => new EditorIcon(IconIDs.PREFAB, "Prefab", "\uf49e"),
        IconIDs.SYSTEM => new EditorIcon(IconIDs.SYSTEM, "System", "\uf085"),
        IconIDs.GEOMETRY => new EditorIcon(IconIDs.GEOMETRY, "Geometry", "\uf5ee"),
        IconIDs.TEXTURE => new EditorIcon(IconIDs.TEXTURE, "Texture", "\uf009"),
        IconIDs.SPRITE => new EditorIcon(IconIDs.SPRITE, "Sprite", "\uf1c5"),
        IconIDs.SPRITE_ATLAS => new EditorIcon(IconIDs.SPRITE_ATLAS, "Sprite Atlas", "\uf302"),
        IconIDs.TILEMAP => new EditorIcon(IconIDs.TILEMAP, "Tilemap", "\uf84c"),
        IconIDs.SHADER_FUNCTION => new EditorIcon(IconIDs.SHADER_FUNCTION, "Shader Function", "\uf121"),
        IconIDs.RENDER_PIPELINE => new EditorIcon(IconIDs.RENDER_PIPELINE, "Render Pipeline", "\uf0e8"),
        IconIDs.RENDER_TARGET => new EditorIcon(IconIDs.RENDER_TARGET, "Render Target", "\uf140"),
        IconIDs.POST_PROCESSING => new EditorIcon(IconIDs.POST_PROCESSING, "Post-Processing", "\uf0d0"),
        IconIDs.PARTICLES => new EditorIcon(IconIDs.PARTICLES, "Particles", "\uf72b"),
        IconIDs.UI_DOCUMENT => new EditorIcon(IconIDs.UI_DOCUMENT, "UI Document", "\uf108"),
        IconIDs.CANVAS => new EditorIcon(IconIDs.CANVAS, "Canvas", "\uf5cb"),
        IconIDs.BUTTON => new EditorIcon(IconIDs.BUTTON, "Button", "\uf152"),
        IconIDs.CURSOR => new EditorIcon(IconIDs.CURSOR, "Cursor", "\uf245"),
        IconIDs.AUDIO_MIXER => new EditorIcon(IconIDs.AUDIO_MIXER, "Audio Mixer", "\uf1de"),
        IconIDs.MICROPHONE => new EditorIcon(IconIDs.MICROPHONE, "Microphone", "\uf130"),
        IconIDs.MUSIC => new EditorIcon(IconIDs.MUSIC, "Music", "\uf001"),
        IconIDs.ANIMATION_CLIP => new EditorIcon(IconIDs.ANIMATION_CLIP, "Animation Clip", "\uf144"),
        IconIDs.BONE => new EditorIcon(IconIDs.BONE, "Bone", "\uf5d7"),
        IconIDs.PHYSICS => new EditorIcon(IconIDs.PHYSICS, "Physics", "\uf24e"),
        IconIDs.COLLIDER => new EditorIcon(IconIDs.COLLIDER, "Collider", "\uf546"),
        IconIDs.RIGID_BODY => new EditorIcon(IconIDs.RIGID_BODY, "Rigid Body", "\uf496"),
        IconIDs.JOINT => new EditorIcon(IconIDs.JOINT, "Joint", "\uf0c1"),
        IconIDs.TRIGGER => new EditorIcon(IconIDs.TRIGGER, "Trigger", "\uf0e7"),
        IconIDs.TERRAIN => new EditorIcon(IconIDs.TERRAIN, "Terrain", "\uf6fc"),
        IconIDs.NAVIGATION => new EditorIcon(IconIDs.NAVIGATION, "Navigation", "\uf14e"),
        IconIDs.WAYPOINT => new EditorIcon(IconIDs.WAYPOINT, "Waypoint", "\uf3c5"),
        IconIDs.GRID => new EditorIcon(IconIDs.GRID, "Grid", "\uf00a"),
        IconIDs.LAYER => new EditorIcon(IconIDs.LAYER, "Layer", "\uf5fd"),
        IconIDs.INPUT => new EditorIcon(IconIDs.INPUT, "Input", "\uf11c"),
        IconIDs.GAMEPAD => new EditorIcon(IconIDs.GAMEPAD, "Gamepad", GAMEPAD),
        IconIDs.SCRIPT => new EditorIcon(IconIDs.SCRIPT, "Script", CODE_FILE),
        IconIDs.SCRIPT_ASSEMBLY => new EditorIcon(IconIDs.SCRIPT_ASSEMBLY, "Script Assembly", "\uf247"),
        IconIDs.TEXT => new EditorIcon(IconIDs.TEXT, "Text", "\uf15c"),
        IconIDs.BINARY => new EditorIcon(IconIDs.BINARY, "Binary", "\uf0a0"),
        IconIDs.PACKAGE => new EditorIcon(IconIDs.PACKAGE, "Package", "\uf466"),
        IconIDs.SETTINGS => new EditorIcon(IconIDs.SETTINGS, "Settings", "\uf013"),
        IconIDs.BUILD => new EditorIcon(IconIDs.BUILD, "Build", "\uf0ad"),
        IconIDs.PLUGIN => new EditorIcon(IconIDs.PLUGIN, "Plugin", "\uf1e6"),
        IconIDs.HIERARCHY => new EditorIcon(IconIDs.HIERARCHY, "Hierarchy", HIERARCHY),
        IconIDs.INSPECTOR => new EditorIcon(IconIDs.INSPECTOR, "Inspector", INSPECTOR),
        IconIDs.STATISTICS => new EditorIcon(IconIDs.STATISTICS, "Statistics", STATS),
        IconIDs.INNO => new EditorIcon(IconIDs.INNO, "InnoEngine", INNO),
        IconIDs.GRAPH => new EditorIcon(IconIDs.GRAPH, "Graph", "\uf126"),
        IconIDs.CONSOLE => new EditorIcon(IconIDs.CONSOLE, "Console", CONSOLE),
        IconIDs.PROFILER => new EditorIcon(IconIDs.PROFILER, "Profiler", "\uf625"),
        IconIDs.DEBUG => new EditorIcon(IconIDs.DEBUG, "Debug", BUG),
        IconIDs.INFO => new EditorIcon(IconIDs.INFO, "Info", CIRCLE_INFO),
        IconIDs.WARNING => new EditorIcon(IconIDs.WARNING, "Warning", TRIANGLE_EXCLAMATION),
        IconIDs.ERROR => new EditorIcon(IconIDs.ERROR, "Error", CIRCLE_XMARK),
        IconIDs.PLAY => new EditorIcon(IconIDs.PLAY, "Play", PLAY),
        IconIDs.PAUSE => new EditorIcon(IconIDs.PAUSE, "Pause", PAUSE),
        IconIDs.STOP => new EditorIcon(IconIDs.STOP, "Stop", STOP),
        IconIDs.SAVE => new EditorIcon(IconIDs.SAVE, "Save", SAVE),
        IconIDs.UNDO => new EditorIcon(IconIDs.UNDO, "Undo", UNDO),
        IconIDs.REDO => new EditorIcon(IconIDs.REDO, "Redo", REDO),
        _ => null
    };
}

internal readonly record struct EditorIcon(
    string id,
    string label,
    string glyph,
    FontFamily? font = null
);

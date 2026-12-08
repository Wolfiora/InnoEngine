using Avalonia.Controls;
using Avalonia.Media;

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

    internal static TextBlock Create(string glyph) => new() { Text = glyph, Classes = { "editor-glyph" } };

    internal static Grid Label(
        string glyph,
        string label
    ) {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Classes = { "editor-icon-label" } };
        var text = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(text, 1);
        row.Children.Add(Create(glyph));
        row.Children.Add(text);
        return row;
    }
}

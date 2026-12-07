using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

internal abstract class AvaloniaStandardPanel : EditorPanel
{
    internal const string C_HIERARCHY = "scene.hierarchy";
    internal const string C_INSPECTOR = "scene.inspector";
    internal const string C_SCENE = "rendering.scene-view";
    internal const string C_GAME = "rendering.game-view";
    internal const string C_SHADER = "rendering.shader-editor";
    internal const string C_ASSETS = "asset.file-browser";
    internal const string C_CONSOLE = "diagnostics.console";
    internal const string C_STATS = "diagnostics.stats";

    // Retained controls are mounted by the workbench. The shared catalog owns their open state and focus requests.
    /// <inheritdoc/>
    protected sealed override void OnDraw(EditorContext context) {}

    [EditorPanel(C_HIERARCHY, "Hierarchy", order: 100, menuPath: "Workspace")]
    internal sealed class Hierarchy : AvaloniaStandardPanel;

    [EditorPanel(C_INSPECTOR, "Inspector", order: 200, menuPath: "Workspace")]
    internal sealed class Inspector : AvaloniaStandardPanel;

    [EditorPanel(C_SCENE, "Scene", order: 210, menuPath: "Viewports")]
    internal sealed class Scene : AvaloniaStandardPanel;

    [EditorPanel(C_GAME, "Game", order: 220, menuPath: "Viewports")]
    internal sealed class Game : AvaloniaStandardPanel;

    [EditorPanel(C_SHADER, "Shader Editor", order: 230, defaultOpen: false, menuPath: "Authoring")]
    internal sealed class Shader : AvaloniaStandardPanel;

    [EditorPanel(C_ASSETS, "Assets", order: 300, menuPath: "Content")]
    internal sealed class Assets : AvaloniaStandardPanel;

    [EditorPanel(C_CONSOLE, "Console", order: 400, menuPath: "Diagnostics")]
    internal sealed class Console : AvaloniaStandardPanel;

    [EditorPanel(C_STATS, "Stats", order: 500, menuPath: "Diagnostics")]
    internal sealed class Statistics : AvaloniaStandardPanel;
}

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Inno.Editor.Avalonia;

internal sealed partial class App(
    Func<Task> start,
    bool showTemplateStatusIcon
) : Application
{
    private static readonly Uri LOGO = new("avares://Inno.Editor.Avalonia/Branding/logo.png");

    private Window? m_aboutWindow;

    /// <inheritdoc/>
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // Fluent and Dock expose Path template parts. Share each font outline for this application's lifetime.
        var icons = new Typeface(EditorIconFonts.icons);
        Resources["EditorDisclosureCollapsedGeometry"] = Outline(EditorIcon.CHEVRON_RIGHT);
        Resources["EditorDisclosureExpandedGeometry"] = Outline(EditorIcon.CHEVRON_DOWN);
        Resources["EditorUpGeometry"] = Outline("\U000F0143");
        Resources["EditorLeftGeometry"] = Outline(EditorIcon.CHEVRON_LEFT);
        Resources["EditorCheckGeometry"] = Outline("\U000F0E1E");
        Resources["EditorIndeterminateGeometry"] = Outline(EditorIcon.MINUS);
        Resources["EditorTreeCollapsedGeometry"] = EditorTreeGuide.CreateDisclosure(false);
        Resources["EditorTreeExpandedGeometry"] = EditorTreeGuide.CreateDisclosure(true);
        Resources["DockIconMenuGeometry"] = Outline("\U000F035C");
        Resources["DockToolIconCloseGeometry"] = Outline(EditorIcon.CLOSE);
        Resources["DockIconPinGeometry"] = Outline("\U000F0404");
        Resources["DockIconPinnedGeometry"] = Outline("\U000F0403");
        Resources["DockIconMaximizeGeometry"] = Outline(EditorIcon.MAXIMIZE);
        Resources["DockIconRestoreGeometry"] = Outline(EditorIcon.RESTORE);

        Geometry Outline(string glyph)
        {
            var text = new FormattedText(
                glyph,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                icons,
                12,
                Brushes.White
            );
            return text.BuildGeometry(default) ?? throw new InvalidOperationException($"Missing editor icon '{glyph}'.");
        }
    }

    /// <inheritdoc/>
    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (showTemplateStatusIcon && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var menu = new NativeMenu();
            var showEditor = new NativeMenuItem("Show InnoEngine Editor");
            showEditor.Click += (
                _,
                _
            ) =>
            {
                Window? window = desktop.Windows.FirstOrDefault(static candidate => (
                    candidate.Classes.Contains("editor-workbench")
                    && candidate.ShowInTaskbar
                ));
                if (window is not null)
                {
                    if (window.WindowState == WindowState.Minimized)
                    {
                        window.WindowState = WindowState.Normal;
                    }
                    window.Activate();
                }
            };
            menu.Add(showEditor);
            var statusIcon = new TrayIcon
            {
                Icon = LoadIcon(),
                Menu = menu,
                ToolTipText = "InnoEngine Editor",
                IsVisible = true
            };
            MacOSProperties.SetIsTemplateIcon(statusIcon, true);
            TrayIcon.SetIcons(this, new TrayIcons { statusIcon });
        }
        Dispatcher.UIThread.Post(async () => await start());
    }

    internal static WindowIcon LoadIcon()
    {
        using Stream image = AssetLoader.Open(LOGO);
        return new WindowIcon(image);
    }

    private void ShowAbout(
        object? sender,
        EventArgs args
    ) {
        if (m_aboutWindow is not null)
        {
            m_aboutWindow.Activate();
            return;
        }
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop
            || desktop.Windows.FirstOrDefault(static window => window.IsVisible) is not Window owner
        ) {
            return;
        }

        var about = new Window
        {
            Title = "About InnoEngine Editor",
            Icon = LoadIcon(),
            Width = 320,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBlock
            {
                Text = $"InnoEngine Editor\nVersion {typeof(App).Assembly.GetName().Version}",
                Margin = new Thickness(24),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            }
        };
        about.Classes.Add("editor-dialog");
        about.Closed += (
            _,
            _
        ) => m_aboutWindow = null;
        m_aboutWindow = about;
        about.Show(owner);
    }
}

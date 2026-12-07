using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Inno.Editor.Avalonia;

internal sealed partial class App(
    Func<Task> start,
    bool showTemplateStatusIcon
) : Application
{
    /// <inheritdoc/>
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <inheritdoc/>
    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (showTemplateStatusIcon && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var menu = new NativeMenu();
            var showEditor = new NativeMenuItem("Show Inno Editor");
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
                Icon = EditorBranding.LoadIcon(),
                Menu = menu,
                ToolTipText = "Inno Editor",
                IsVisible = true
            };
            MacOSProperties.SetIsTemplateIcon(statusIcon, true);
            TrayIcon.SetIcons(this, new TrayIcons { statusIcon });
        }
        Dispatcher.UIThread.Post(async () => await start());
    }
}

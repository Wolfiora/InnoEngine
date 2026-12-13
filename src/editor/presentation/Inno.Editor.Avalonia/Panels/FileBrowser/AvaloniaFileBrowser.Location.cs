using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.IO;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaFileBrowser
{
    private readonly PathBoundary m_paths = new();
    private readonly TextBox m_location = new() { Classes = { "asset-location" }, IsEnabled = false };
    private readonly TextBlock m_locationError = new() { Classes = { "asset-location-error" }, IsVisible = false };

    private readonly TextBlock m_locationPrefix = new()
    {
        Classes = { "secondary" },
        Margin = new Thickness(7, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false
    };

    private void AddLocationField(Grid toolbar)
    {
        toolbar.RowDefinitions = new RowDefinitions("Auto,Auto");
        m_location.InnerLeftContent = m_locationPrefix;
        AutomationProperties.SetName(m_location, "File path");
        AutomationProperties.SetHelpText(m_location, "Enter a folder path in the selected source. Press Enter to open it.");
        AutomationProperties.SetLiveSetting(m_locationError, AutomationLiveSetting.Polite);
        SetColumn(m_location, 4);
        SetRow(m_locationError, 1);
        SetColumnSpan(m_locationError, 5);
        toolbar.Children.Add(m_location);
        toolbar.Children.Add(m_locationError);
        m_location.GotFocus += (
            _,
            _
        ) => ResetLocation();
        m_location.KeyDown += OnLocationKeyDown;
        m_location.TextChanging += (
            _,
            _
        ) => SetLocationError(null);
        m_location.LostFocus += (
            _,
            _
        ) => ResetLocation();
        ResetLocation();
    }

    private void ResetLocation()
    {
        const string ROOT_LABEL = @"\~";
        bool editing = m_location.IsFocused;
        string suffix = m_directory is { } path ? FormatLocation(path, editing) : string.Empty;
        m_locationPrefix.Text = m_directory?.source == AssetSourceID.project ? @"Assets:\" : @"Plugins:\";
        m_location.PlaceholderText = suffix.Length == 0 ? ROOT_LABEL : null;
        m_location.Text = suffix.Length == 0 && !editing ? ROOT_LABEL : suffix;
        SetLocationError(null);
    }

    private void OnLocationKeyDown(
        object? sender,
        KeyEventArgs args
    ) {
        if (args.Key == Key.Enter)
        {
            OpenLocation(m_location.Text ?? string.Empty);
            args.Handled = true;
        }
        else if (args.Key == Key.Escape)
        {
            ResetLocation();
            args.Handled = true;
        }
    }

    private void OpenLocation(string text)
    {
        string relative = text.Trim().Replace('\\', '/');
        string[] segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (relative.StartsWith('/') || relative.Contains(':')
            || segments.Any(static segment => segment is "." or "..")
        ) {
            SetLocationError("Enter a folder path within the selected source.");
            return;
        }
        bool project = m_directory?.source == AssetSourceID.project;
        if (!project && segments.Length == 0)
        {
            Navigate(null);
            ResetLocation();
            return;
        }

        if (!TryResolveLocation(project, segments, out AssetPath directory))
        {
            SetLocationError("Folder not found in the selected source.");
            return;
        }
        Navigate(directory);
        ResetLocation();
    }

    private bool TryResolveLocation(
        bool project,
        string[] segments,
        out AssetPath directory
    ) {
        directory = default;
        try
        {
            AssetSourceID source = project ? AssetSourceID.project : new AssetSourceID(segments[0]);
            if ((!project && source == AssetSourceID.project)
                || !m_fileMounts.TryGetValue(source, out AssetSourceMount? mount)
            ) {
                return false;
            }
            int start = project ? 0 : 1;
            directory = new AssetPath(source, string.Join("/", segments, start, segments.Length - start));
            if (!m_folderItems.ContainsKey(directory))
            {
                return false;
            }
            string path = m_paths.Resolve(mount.rootPath, directory.localPath);
            return Directory.Exists(m_paths.RequireUnlinkedPath(mount.rootPath, path));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void SetLocationError(string? message)
    {
        m_location.Classes.Set("invalid", message is not null);
        m_locationError.Text = message;
        m_locationError.IsVisible = message is not null;
    }

    private static string FormatLocation(
        AssetPath path,
        bool editing
    ) {
        string localPath = path.localPath;
        if (localPath.Length == 0)
        {
            return path.source == AssetSourceID.project ? string.Empty : path.source.value;
        }
        if (!editing)
        {
            return localPath[(localPath.LastIndexOf('/') + 1)..];
        }
        string relative = localPath.Replace('/', '\\');
        return path.source == AssetSourceID.project ? relative : path.source.value + @"\" + relative;
    }
}

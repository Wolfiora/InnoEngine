using System;
using System.IO;

namespace Inno.Editor.ImGui;

/// <summary>
/// Provides the initial per-project layout of the ImGui workbench.
/// </summary>
public static class ImGuiDefaultLayout
{
    private const string C_RESOURCE_NAME = "Inno.Editor.ImGui.DefaultEditorLayout.ini";

    /// <summary>
    /// Gets the default layout document supplied by this presentation.
    /// </summary>
    public static string document { get; } = ReadDocument();

    private static string ReadDocument()
    {
        using Stream stream = typeof(ImGuiDefaultLayout).Assembly.GetManifestResourceStream(C_RESOURCE_NAME)
                              ?? throw new InvalidOperationException("The standard Editor layout resource is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

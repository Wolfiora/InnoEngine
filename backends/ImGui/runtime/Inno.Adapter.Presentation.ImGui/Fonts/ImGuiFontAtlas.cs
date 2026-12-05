using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Inno.Native.ImGui;

using ImGuiNative = Inno.Native.ImGui.ImGui;

namespace Inno.Adapter.Presentation.ImGui;

/// <summary>
/// Loads context-owned font faces and registers their borrowed handles for the lifetime of an ImGui context.
/// </summary>
public static unsafe class ImGuiFontAtlas
{
    private const float C_DEFAULT_FONT_SIZE_PIXELS = 16f;
    private const float C_DEFAULT_ICON_SIZE_PIXELS = 14f;
    private const string C_DEFAULT_FONTS_DIRECTORY_RELATIVE_PATH = "BuiltIn/Fonts";
    private const string C_DEFAULT_ICONS_DIRECTORY_RELATIVE_PATH = "BuiltIn/Icons";
    private const string C_DEFAULT_FONT_FILE_NAME = "JetBrainsMono-Regular.ttf";

    /// <summary>
    /// Loads the bundled faces into a newly created context on its owner thread.
    /// </summary>
    /// <param name="context">
    /// Live context borrowed on its owner thread.
    /// </param>
    public static void Initialize(ImGuiNativeContext* context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ImGuiNative.Raw.SetCurrentContext(context);
        ImGuiIO* io = ImGuiNative.Raw.GetIO();
        ImFontAtlas* fonts = io->Fonts;
        ImGuiNative.Raw.Clear(fonts);

        ResolveFontPaths(out List<string> fontPaths, out List<string> iconFontPaths);
        var styleFonts = new Dictionary<ImGuiFontStyle, nint>();
        ImFont* defaultFont = null;
        int preferredIndex = FindPreferredFontIndex(fontPaths);
        for (int i = 0; i < fontPaths.Count; i++)
        {
            ImFont* loadedFont = LoadFont(fonts, fontPaths[i], C_DEFAULT_FONT_SIZE_PIXELS);
            if (loadedFont is null)
            {
                continue;
            }

            MergeIconFontsIntoCurrentBaseFont(fonts, iconFontPaths);
            styleFonts[GetFontStyle(fontPaths[i])] = (nint)loadedFont;
            if (i == preferredIndex)
            {
                defaultFont = loadedFont;
            }
            else if (defaultFont is null)
            {
                defaultFont = loadedFont;
            }
        }

        if (defaultFont is null)
        {
            defaultFont = LoadDefaultFont(fonts);
            if (defaultFont is not null)
            {
                MergeIconFontsIntoCurrentBaseFont(fonts, iconFontPaths);
            }
        }

        io->FontDefault = defaultFont;
        if (defaultFont is not null && !styleFonts.ContainsKey(ImGuiFontStyle.Regular))
        {
            styleFonts[ImGuiFontStyle.Regular] = (nint)defaultFont;
        }
        ImGuiFont.RegisterContext(context, styleFonts);
    }

    /// <summary>
    /// Loads a custom face into its owning context before the first frame.
    /// </summary>
    /// <param name="context">
    /// Live context borrowed on its owner thread.
    /// </param>
    /// <param name="style">
    /// Face to register or replace.
    /// </param>
    /// <param name="filePath">
    /// Path to the font file.
    /// </param>
    /// <param name="fontSizePixels">
    /// Positive unscaled size in pixels.
    /// </param>
    public static void RegisterStyle(
        ImGuiNativeContext* context,
        ImGuiFontStyle style,
        string filePath,
        float fontSizePixels
    ) {
        ImGuiFont.ValidateStyle(style);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!float.IsFinite(fontSizePixels) || fontSizePixels <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSizePixels));
        }

        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The font file does not exist.", fullPath);
        }

        ImGuiNative.Raw.SetCurrentContext(context);
        ImGuiIO* io = ImGuiNative.Raw.GetIO();
        ImFont* loadedFont = LoadFont(io->Fonts, fullPath, fontSizePixels);
        if (loadedFont is null)
        {
            throw new InvalidOperationException($"Could not load the font '{fullPath}'.");
        }

        ResolveFontPaths(out _, out List<string> iconFontPaths);
        MergeIconFontsIntoCurrentBaseFont(io->Fonts, iconFontPaths);
        ImGuiFont.RegisterStyle(context, style, (nint)loadedFont);
        if (style == ImGuiFontStyle.Regular)
        {
            io->FontDefault = loadedFont;
        }
    }

    /// <summary>
    /// Forgets borrowed font handles before the owner destroys its native context.
    /// </summary>
    /// <param name="context">
    /// Live context borrowed on its owner thread.
    /// </param>
    public static void Release(ImGuiNativeContext* context) => ImGuiFont.UnregisterContext(context);

    private static ImGuiFontStyle GetFontStyle(string fontPath)
    {
        string name = Path.GetFileNameWithoutExtension(fontPath);
        bool bold = name.Contains("Bold", StringComparison.OrdinalIgnoreCase);
        bool italic = name.Contains("Italic", StringComparison.OrdinalIgnoreCase);
        return (bold ? ImGuiFontStyle.Bold : ImGuiFontStyle.Regular)
               | (italic ? ImGuiFontStyle.Italic : ImGuiFontStyle.Regular);
    }

    private static int FindPreferredFontIndex(List<string> fontPaths)
    {
        if (fontPaths.Count == 0 || string.IsNullOrWhiteSpace(C_DEFAULT_FONT_FILE_NAME))
        {
            return -1;
        }

        for (int i = 0; i < fontPaths.Count; i++)
        {
            string fileName = Path.GetFileName(fontPaths[i]);
            if (fileName.Equals(C_DEFAULT_FONT_FILE_NAME, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static void ResolveFontPaths(
        out List<string> baseFonts,
        out List<string> iconFonts
    ) {
        baseFonts = [];
        iconFonts = [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string fontDirectory in ResolveAssetDirectories(C_DEFAULT_FONTS_DIRECTORY_RELATIVE_PATH))
        {
            CollectFontFiles(fontDirectory, baseFonts, seen, includeSubdirectories: false);
        }

        foreach (string iconDirectory in ResolveAssetDirectories(C_DEFAULT_ICONS_DIRECTORY_RELATIVE_PATH))
        {
            CollectFontFiles(iconDirectory, iconFonts, seen, includeSubdirectories: false);
        }

        baseFonts.Sort(StringComparer.OrdinalIgnoreCase);
        iconFonts.Sort(StringComparer.OrdinalIgnoreCase);
    }

    private static List<string> ResolveAssetDirectories(string relativePath)
    {
        List<string> directories = [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, relativePath),
            Path.Combine(Path.GetDirectoryName(typeof(ImGuiFontAtlas).Assembly.Location) ?? string.Empty, relativePath)
        ];

        foreach (string candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(candidate);
            if (Directory.Exists(fullPath) && seen.Add(fullPath))
            {
                directories.Add(fullPath);
            }
        }

        return directories;
    }

    private static void CollectFontFiles(
        string directory,
        List<string> output,
        HashSet<string> seen,
        bool includeSubdirectories
    ) {
        SearchOption searchOption = includeSubdirectories ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        string[] fontFiles = Directory.GetFiles(directory, "*.*", searchOption);
        foreach (string fontFile in fontFiles)
        {
            string extension = Path.GetExtension(fontFile);
            if (!extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".otf", StringComparison.OrdinalIgnoreCase)
            ) {
                continue;
            }

            string fullPath = Path.GetFullPath(fontFile);
            if (seen.Add(fullPath))
            {
                output.Add(fullPath);
            }
        }
    }

    private static unsafe void MergeIconFontsIntoCurrentBaseFont(
        ImFontAtlas* fonts,
        List<string> iconFontPaths
    ) {
        if (iconFontPaths.Count == 0)
        {
            return;
        }

        for (int index = 0; index < iconFontPaths.Count; index++)
        {
            ImFontConfig* mergeConfig = ImGuiNative.Raw.ImFontConfig();
            mergeConfig->MergeMode = 1;
            mergeConfig->PixelSnapH = 1;
            try
            {
                _ = LoadFont(fonts, iconFontPaths[index], C_DEFAULT_ICON_SIZE_PIXELS, mergeConfig);
            }
            finally
            {
                ImGuiNative.Raw.Destroy(mergeConfig);
            }
        }
    }

    private static unsafe ImFont* LoadFont(
        ImFontAtlas* fonts,
        string filePath,
        float fontSizePixels,
        ImFontConfig* config = null
    ) {
        int length = Encoding.UTF8.GetByteCount(filePath);
        Span<byte> encoded = length < 1024 ? stackalloc byte[1024] : new byte[checked(length + 1)];
        Encoding.UTF8.GetBytes(filePath, encoded);
        encoded[length] = 0;
        fixed (byte* filename = encoded)
        {
            return ImGuiNative.Raw.AddFontFromFileTTF(fonts, (sbyte*)filename, fontSizePixels, config, null);
        }
    }

    private static unsafe ImFont* LoadDefaultFont(ImFontAtlas* fonts) => ImGuiNative.Raw.AddFontDefault(fonts, null);
}

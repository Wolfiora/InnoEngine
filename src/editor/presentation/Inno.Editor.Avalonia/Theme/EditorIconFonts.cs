using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Logging;
using Inno.Editor.Icons;

namespace Inno.Editor.Avalonia;

internal sealed class EditorIconFonts(Logger log) : IDisposable
{
    internal const string TEXT_FAMILY = "avares://Inno.Editor.Avalonia/Fonts#JetBrains Maple Mono";

    private readonly Dictionary<string, IconFont?> m_fonts = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_used = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the bundled family for interface text and source code.
    /// </summary>
    public static FontFamily text { get; } = new(TEXT_FAMILY);

    /// <summary>
    /// Gets the bundled solid icon family.
    /// </summary>
    public static FontFamily icons { get; } = new("avares://Inno.Editor.Avalonia/Icons#Material Design Icons");

    /// <summary>
    /// Gets the separate family containing the engine logo.
    /// </summary>
    public static FontFamily brand { get; } = new("avares://Inno.Editor.Avalonia/Icons#InnoEngine Icons");

    /// <inheritdoc/>
    public void Dispose()
    {
        m_used.Clear();
        RetireUnused();
    }

    internal EditorIcon? Read(
        AssetPipeline pipeline,
        Guid fontAssetID,
        AssetArtifactKey fontKey,
        string iconID,
        string text
    ) {
        IconFont? font = ReadFont(pipeline, fontAssetID, fontKey);
        if (font is null)
        {
            return null;
        }
        ReadOnlySpan<char> remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out Rune rune, out int consumed) != OperationStatus.Done
                || font.face.CharacterToGlyphMap.GetGlyph(rune.Value) == 0
            ) {
                return null;
            }
            remaining = remaining[consumed..];
        }
        return new EditorIcon(iconID, iconID, text, font.family);
    }

    internal void RetireUnused()
    {
        string[] unused = m_fonts.Keys.Where(hash => !m_used.Contains(hash)).ToArray();
        foreach (string hash in unused)
        {
            if (m_fonts.Remove(hash, out IconFont? font) && font is not null)
            {
                FontManager.Current.RemoveFontCollection(font.key);
            }
        }
        m_used.Clear();
    }

    private IconFont? ReadFont(
        AssetPipeline pipeline,
        Guid fontAssetID,
        AssetArtifactKey fontKey
    ) {
        try
        {
            using ArtifactLease artifact = pipeline.AcquireArtifact(fontAssetID, EditorFontIcons.FONT_DATA_OUTPUT);
            if (artifact.info.key != fontKey)
            {
                return null;
            }
            string hash = artifact.info.contentHash;
            if (!m_fonts.TryGetValue(hash, out IconFont? font))
            {
                font = Load(artifact);
                m_fonts.Add(hash, font);
            }
            m_used.Add(hash);
            return font;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException)
        {
            log.Write(LogLevel.Warn, $"Could not load icon font asset '{fontAssetID}': {exception.Message}");
        }
        return null;
    }

    private static IconFont? Load(ArtifactLease artifact)
    {
        using Stream stream = artifact.OpenRead();
        var key = new Uri($"fonts:inno-icon-{Guid.NewGuid():N}");
        var collection = new IconFontCollection(key);
        if (collection.TryAddGlyphTypeface(stream, out GlyphTypeface? face))
        {
            var family = new FontFamily($"{key}#{face.FamilyName}");
            FontManager.Current.AddFontCollection(collection);
            return new IconFont(key, family, face);
        }
        face?.Dispose();
        ((IDisposable)collection).Dispose();
        return null;
    }

    private sealed class IconFontCollection(Uri key) : FontCollectionBase
    {
        /// <inheritdoc/>
        public override Uri Key => key;
    }

    private sealed record IconFont(
        Uri key,
        FontFamily family,
        GlyphTypeface face
    );
}

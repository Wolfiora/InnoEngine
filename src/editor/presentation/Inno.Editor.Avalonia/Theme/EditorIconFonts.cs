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

namespace Inno.Editor.Avalonia;

internal sealed class EditorIconFonts(Logger log) : IDisposable
{
    private const string C_FONT_DATA = "font-data";
    private readonly Dictionary<string, IconFont?> m_fonts = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_used = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public void Dispose()
    {
        m_used.Clear();
        RetireUnused();
    }

    internal EditorIcon? Read(
        AssetPipeline pipeline,
        Guid fontAssetID,
        string iconID,
        string text
    ) {
        if (!pipeline.TryGetArtifact(fontAssetID, C_FONT_DATA, out AssetArtifactInfo? artifact) || artifact is null)
        {
            return null;
        }

        string hash = artifact.contentHash;
        m_used.Add(hash);
        if (!m_fonts.TryGetValue(hash, out IconFont? font))
        {
            font = Load(pipeline, fontAssetID);
            m_fonts.Add(hash, font);
        }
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

    private IconFont? Load(
        AssetPipeline pipeline,
        Guid fontAssetID
    ) {
        try
        {
            using ArtifactLease artifact = pipeline.AcquireArtifact(fontAssetID, C_FONT_DATA);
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
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException)
        {
            log.Write(LogLevel.Warn, $"Could not load icon font asset '{fontAssetID}': {exception.Message}");
        }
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

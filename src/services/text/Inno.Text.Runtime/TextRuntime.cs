using System;
using System.Collections.Generic;
using System.IO;
using Inno.Assets;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Text.Runtime;

/// <summary>
/// Owns imported font leases and a replaceable Unicode shaping backend for one runtime session.
/// </summary>
[RuntimeModule("inno.runtime.text", order = -800, backend = typeof(ITextBackend))]
public sealed class TextRuntime : RuntimeModule, ITextService
{
    private readonly TextExecutionContext m_textExecutionContext = new();
    private readonly Dictionary<FontKey, LoadedFont> m_fonts = [];
    private ITextBackend m_backend = null!;
    private IAssetArtifactLookup m_artifacts = null!;
    private bool m_disposed;

    /// <summary>
    /// Binds this runtime to the current asynchronous execution context.
    /// </summary>
    /// <returns>
    /// The caller-owned binding scope.
    /// </returns>
    public IDisposable EnterExecutionScope()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_textExecutionContext.EnterScope(this);
    }

    /// <summary>
    /// Shapes one Unicode string with an imported font.
    /// </summary>
    /// <param name="font">
    /// The imported font source.
    /// </param>
    /// <param name="text">
    /// The Unicode source text.
    /// </param>
    /// <param name="style">
    /// Font selection and sizing.
    /// </param>
    /// <param name="options">
    /// Language, script, and direction hints.
    /// </param>
    /// <returns>
    /// The immutable shaped layout.
    /// </returns>
    public TextLayout Shape(
        FontAsset font,
        string text,
        TextStyle style,
        TextShapingOptions options
    ) {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        LoadedFont loaded = GetOrLoad(font, style.faceIndex);
        return m_backend.Shape(loaded.handle, text, style, options);
    }

    /// <summary>
    /// Rasterizes one glyph from an imported font.
    /// </summary>
    /// <param name="font">
    /// The imported font source.
    /// </param>
    /// <param name="faceIndex">
    /// The zero-based collection face index.
    /// </param>
    /// <param name="glyphID">
    /// The font-specific glyph identifier.
    /// </param>
    /// <param name="fontSize">
    /// The positive logical pixel size.
    /// </param>
    /// <returns>
    /// The immutable glyph bitmap.
    /// </returns>
    public GlyphBitmap Rasterize(
        FontAsset font,
        int faceIndex,
        uint glyphID,
        float fontSize
    ) {
        ArgumentNullException.ThrowIfNull(font);
        if (!float.IsFinite(fontSize) || fontSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        }
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_backend.Rasterize(GetOrLoad(font, faceIndex).handle, glyphID, fontSize);
    }

    /// <param name="context">
    /// The active module owner.
    /// </param>
    /// <inheritdoc/>
    protected override void OnStart(RuntimeContext context)
    {
        ITextBackend backend = context.backends.Get<ITextBackend>();
        Inno.Assets.IAssetArtifactLookup artifacts = context.content.artifacts;
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(artifacts);
        m_backend = backend;
        m_artifacts = artifacts;
    }

    /// <summary>
    /// Binds the script-facing text facade for the complete runtime frame.
    /// </summary>
    /// <param name="context">
    /// The current runtime context.frame.
    /// </param>
    protected override void OnBeginFrame(RuntimeContext context) => OwnFrameScope(EnterExecutionScope());

    /// <summary>
    /// Releases every native face and retained immutable artifact before the backend.
    /// </summary>
    /// <param name="context">
    /// The active module owner.
    /// </param>
    protected override void OnStop(RuntimeContext context)
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        List<Exception> failures = [];
        foreach (LoadedFont font in m_fonts.Values)
        {
            try
            {
                m_backend.ReleaseFont(font.handle);
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
            try
            {
                font.artifact.Dispose();
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }
        m_fonts.Clear();
        try
        {
            m_backend.Dispose();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Text runtime retirement failed.", failures);
        }
    }

    private LoadedFont GetOrLoad(
        FontAsset font,
        int faceIndex
    ) {
        FontMetadata metadata = font.metadata
                                ?? throw new InvalidOperationException("The font has no imported runtime metadata.");
        if (font.isMissing)
        {
            throw new InvalidOperationException("The font asset is missing.");
        }
        if ((uint)faceIndex >= (uint)metadata.faceCount)
        {
            throw new ArgumentOutOfRangeException(nameof(faceIndex));
        }
        var key = new FontKey(font.identity.persistentID, font.contentVersion, faceIndex);
        if (m_fonts.TryGetValue(key, out LoadedFont? loaded))
        {
            return loaded;
        }

        ArtifactLease artifact = m_artifacts.AcquireArtifact(font.identity.persistentID, "font-data");
        try
        {
            byte[] bytes = artifact.ReadAllBytes();
            TextFontHandle handle = m_backend.LoadFont(bytes, faceIndex);
            if (!handle.isValid)
            {
                throw new InvalidOperationException("The text backend rejected the imported font face.");
            }
            loaded = new LoadedFont(handle, artifact);
            m_fonts.Add(key, loaded);
            return loaded;
        }
        catch
        {
            artifact.Dispose();
            throw;
        }
    }

    private readonly record struct FontKey(
        Guid persistentID,
        long version,
        int faceIndex
    );

    private sealed record LoadedFont(
        TextFontHandle handle,
        ArtifactLease artifact
    );
}

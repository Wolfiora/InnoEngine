using System;
using System.Text;
using System.Threading;
using Inno.Core.Identity;
using Inno.Native.Text;
using Inno.Text;

namespace Inno.Adapter.Text.FreeTypeHarfBuzz;

/// <summary>
/// Implements Unicode shaping and glyph rasterization through pinned FreeType and HarfBuzz sources.
/// </summary>
public sealed unsafe partial class FreeTypeHarfBuzzTextBackend : ITextBackend
{
    private readonly Lock m_gate = new();
    private readonly ulong m_generation = (ulong)IdentityDomainManager.instance.Allocate().value << 32;
    private readonly TextNativeModule m_module;
    private InnoTextFontAdapterRuntime* m_runtime;
    private bool m_disposed;

    /// <summary>
    /// Creates and validates a native text context.
    /// </summary>
    public FreeTypeHarfBuzzTextBackend()
    {
        m_module = new TextNativeModule();
        try
        {
            m_runtime = InvokeCreateSession();
            if (m_runtime is null)
            {
                throw new InvalidOperationException("The native text backend returned a null context.");
            }
        }
        catch
        {
            m_module.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Loads one face from encoded OpenType data.
    /// </summary>
    /// <param name="data">
    /// The complete encoded font source.
    /// </param>
    /// <param name="faceIndex">
    /// The zero-based collection face index.
    /// </param>
    /// <returns>
    /// A generation-local face handle.
    /// </returns>
    public TextFontHandle LoadFont(
        ReadOnlySpan<byte> data,
        int faceIndex
    ) {
        using Lock.Scope scope = m_gate.EnterScope();
        EnsureActive();
        if (data.IsEmpty)
        {
            throw new ArgumentException("Font data cannot be empty.", nameof(data));
        }
        ArgumentOutOfRangeException.ThrowIfNegative(faceIndex);
        ulong handle = 0;
        ThrowIfFailed(InvokeLoadFont(data, faceIndex, ref handle), "load font");
        // Native face numbers restart with every FreeType runtime.
        if (handle > uint.MaxValue)
        {
            ThrowIfFailed(InvokeReleaseFont(handle), "release unrepresentable font");
            throw new InvalidOperationException("The text backend exhausted its font handles.");
        }
        return new TextFontHandle(m_generation | handle);
    }

    /// <summary>
    /// Releases one loaded face.
    /// </summary>
    /// <param name="font">
    /// The face handle to release.
    /// </param>
    public void ReleaseFont(TextFontHandle font)
    {
        using Lock.Scope scope = m_gate.EnterScope();
        EnsureActive();
        if (!font.isValid)
        {
            return;
        }
        ThrowIfFailed(InvokeReleaseFont(RequireFont(font)), "release font");
    }

    /// <summary>
    /// Shapes one Unicode string into positioned glyphs.
    /// </summary>
    /// <param name="font">
    /// The loaded face.
    /// </param>
    /// <param name="text">
    /// The Unicode source text.
    /// </param>
    /// <param name="style">
    /// Font size and spacing.
    /// </param>
    /// <param name="options">
    /// Language, script, and direction hints.
    /// </param>
    /// <returns>
    /// The immutable layout.
    /// </returns>
    public TextLayout Shape(
        TextFontHandle font,
        string text,
        TextStyle style,
        TextShapingOptions options
    ) {
        using Lock.Scope scope = m_gate.EnterScope();
        EnsureActive();
        ulong handle = RequireFont(font);
        ArgumentNullException.ThrowIfNull(text);
        byte[] textBytes = Utf8(text);
        byte[] languageBytes = Utf8(options.language ?? string.Empty);
        byte[] scriptBytes = Utf8(options.script ?? string.Empty);
        uint glyphCount = 0;
        fixed (byte* textPointer = textBytes)
        fixed (byte* languagePointer = languageBytes)
        fixed (byte* scriptPointer = scriptBytes)
        {
            ThrowIfFailed(
                InvokeShapeUtf8(
                    handle,
                    textPointer,
                    checked((uint)(textBytes.Length - 1)),
                    style.fontSize,
                    (Direction)options.direction,
                    languagePointer,
                    scriptPointer,
                    (InnoTextFontAdapterGlyph*)null,
                    0,
                    &glyphCount
                ),
                "query shaped glyph count"
            );
            var nativeGlyphs = new InnoTextFontAdapterGlyph[checked((int)glyphCount)];
            if (nativeGlyphs.Length > 0)
            {
                fixed (InnoTextFontAdapterGlyph* glyphPointer = nativeGlyphs)
                {
                    ThrowIfFailed(
                        InvokeShapeUtf8(
                            handle,
                            textPointer,
                            checked((uint)(textBytes.Length - 1)),
                            style.fontSize,
                            (Direction)options.direction,
                            languagePointer,
                            scriptPointer,
                            glyphPointer,
                            checked((uint)nativeGlyphs.Length),
                            &glyphCount
                        ),
                        "shape text"
                    );
                }
            }

            var glyphs = new TextGlyph[nativeGlyphs.Length];
            float width = 0f;
            for (int index = 0; index < nativeGlyphs.Length; index++)
            {
                InnoTextFontAdapterGlyph glyph = nativeGlyphs[index];
                float advanceX = glyph.AdvanceX;
                float advanceY = glyph.AdvanceY;
                if (options.direction is TextDirection.TopToBottom or TextDirection.BottomToTop)
                {
                    advanceY += MathF.CopySign(style.letterSpacing, advanceY == 0f ? 1f : advanceY);
                }
                else
                {
                    advanceX += MathF.CopySign(style.letterSpacing, advanceX == 0f ? 1f : advanceX);
                }
                width += MathF.Abs(advanceX);
                glyphs[index] = new TextGlyph(
                    glyph.GlyphId,
                    glyph.Cluster,
                    advanceX,
                    advanceY,
                    glyph.OffsetX,
                    glyph.OffsetY
                );
            }
            InnoTextFontAdapterMetrics metrics = default;
            ThrowIfFailed(InvokeGetMetrics(handle, style.fontSize, ref metrics), "query font metrics");
            var publicMetrics = new TextMetrics(
                metrics.Ascender,
                metrics.Descender,
                metrics.LineHeight,
                metrics.UnderlinePosition,
                metrics.UnderlineThickness
            );
            return new TextLayout(glyphs, publicMetrics, width, MathF.Max(0f, metrics.LineHeight));
        }
    }

    /// <summary>
    /// Rasterizes one shaped glyph into 8-bit coverage.
    /// </summary>
    /// <param name="font">
    /// The loaded face.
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
        TextFontHandle font,
        uint glyphID,
        float fontSize
    ) {
        using Lock.Scope scope = m_gate.EnterScope();
        EnsureActive();
        ulong handle = RequireFont(font);
        if (!float.IsFinite(fontSize) || fontSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        }
        InnoTextFontAdapterBitmap bitmap = default;
        ThrowIfFailed(InvokeRasterizeGlyph(handle, glyphID, fontSize, null, 0, &bitmap), "query glyph bitmap");
        var pixels = new byte[checked((int)bitmap.ByteLength)];
        if (pixels.Length > 0)
        {
            fixed (byte* pixelPointer = pixels)
            {
                ThrowIfFailed(
                    InvokeRasterizeGlyph(
                        handle,
                        glyphID,
                        fontSize,
                        pixelPointer,
                        checked((uint)pixels.Length),
                        &bitmap
                    ),
                    "rasterize glyph"
                );
            }
        }
        return new GlyphBitmap(bitmap.Width, bitmap.Height, bitmap.BearingX, bitmap.BearingY, bitmap.AdvanceX, pixels);
    }

    /// <summary>
    /// Releases the native text context and every remaining face.
    /// </summary>
    public void Dispose()
    {
        using Lock.Scope scope = m_gate.EnterScope();
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        InvokeDestroySession();
        m_runtime = null;
        m_module.Dispose();
    }

    private void EnsureActive() => ObjectDisposedException.ThrowIf(m_disposed, this);

    private ulong RequireFont(TextFontHandle font)
    {
        if (!font.isValid)
        {
            throw new ArgumentException("A valid font handle is required.", nameof(font));
        }
        if ((font.value & ~(ulong)uint.MaxValue) != m_generation)
        {
            throw new InvalidOperationException("The font does not belong to this text backend.");
        }
        return font.value & uint.MaxValue;
    }

    private void ThrowIfFailed(
        Result result,
        string operation
    ) {
        if (result != Result.Success)
        {
            throw new InvalidOperationException(
                $"Failed to {operation}: {InvokeResultMessage(result) ?? result.ToString()}."
            );
        }
    }

    private static byte[] Utf8(string value)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(value) + 1];
        Encoding.UTF8.GetBytes(value, bytes);
        return bytes;
    }
}

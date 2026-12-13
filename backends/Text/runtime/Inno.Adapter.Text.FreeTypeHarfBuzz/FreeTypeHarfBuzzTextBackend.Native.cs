using System;
using System.Runtime.InteropServices;
using Inno.Native.Text;

namespace Inno.Adapter.Text.FreeTypeHarfBuzz;

public sealed unsafe partial class FreeTypeHarfBuzzTextBackend
{
    private InnoTextFontAdapterRuntime* InvokeCreateSession()
    {
        InnoTextFontAdapterRuntime* runtime = null;
        BgcsInnoTextError* error = null;
        CheckBridge(m_module.raw.CreateRuntime(&runtime, &error), error);
        return runtime;
    }

    private void InvokeDestroySession()
    {
        BgcsInnoTextError* error = null;
        CheckBridge(m_module.raw.DestroyRuntime(m_runtime, &error), error);
    }

    private Result InvokeLoadFont(
        ReadOnlySpan<byte> data,
        int faceIndex,
        ref ulong handle
    ) {
        Result result = default;
        BgcsInnoTextError* error = null;
        fixed (byte* bytes = data)
        fixed (ulong* destination = &handle)
        {
            CheckBridge(
                m_module.raw.LoadFont(m_runtime, bytes, checked((uint)data.Length), faceIndex, destination, &result, &error),
                error
            );
        }
        return result;
    }

    private Result InvokeReleaseFont(ulong handle)
    {
        Result result = default;
        BgcsInnoTextError* error = null;
        CheckBridge(m_module.raw.ReleaseFont(m_runtime, handle, &result, &error), error);
        return result;
    }

    private Result InvokeShapeUtf8(
        ulong handle,
        byte* text,
        uint textLength,
        float fontSize,
        Direction direction,
        byte* language,
        byte* script,
        InnoTextFontAdapterGlyph* glyphs,
        uint capacity,
        uint* count
    ) {
        Result result = default;
        BgcsInnoTextError* error = null;
        // BGCS verifies every DTO field, offset, size and alignment in the native bridge.
        CheckBridge(
            m_module.raw.ShapeUtf8(
                m_runtime,
                handle,
                (sbyte*)text,
                textLength,
                fontSize,
                direction,
                (sbyte*)language,
                (sbyte*)script,
                (InnoTextFontAdapterGlyphNative*)glyphs,
                capacity,
                count,
                &result,
                &error
            ),
            error
        );
        return result;
    }

    private Result InvokeGetMetrics(
        ulong handle,
        float fontSize,
        ref InnoTextFontAdapterMetrics metrics
    ) {
        Result result = default;
        BgcsInnoTextError* error = null;
        fixed (InnoTextFontAdapterMetrics* destination = &metrics)
        {
            CheckBridge(
                m_module.raw.GetMetrics(
                    m_runtime,
                    handle,
                    fontSize,
                    (InnoTextFontAdapterMetricsNative*)destination,
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeRasterizeGlyph(
        ulong handle,
        uint glyphID,
        float fontSize,
        byte* pixels,
        uint capacity,
        InnoTextFontAdapterBitmap* bitmap
    ) {
        Result result = default;
        BgcsInnoTextError* error = null;
        CheckBridge(
            m_module.raw.RasterizeGlyph(
                m_runtime,
                handle,
                glyphID,
                fontSize,
                pixels,
                capacity,
                (InnoTextFontAdapterBitmapNative*)bitmap,
                &result,
                &error
            ),
            error
        );
        return result;
    }

    private string? InvokeResultMessage(Result result)
    {
        sbyte* message = null;
        BgcsInnoTextError* error = null;
        CheckBridge(m_module.raw.ResultMessage(result, &message, &error), error);
        return Marshal.PtrToStringUTF8((nint)message);
    }

    private void CheckBridge(
        int status,
        BgcsInnoTextError* error
    ) {
        if (status == 0 && error is null)
        {
            return;
        }
        try
        {
            string? message = error is null ? null : Marshal.PtrToStringUTF8((nint)m_module.raw.BgcsInnoTextErrorMessage(error));
            throw new InvalidOperationException(
                $"The text bridge failed with status {status}: {message ?? "No native error text is available."}"
            );
        }
        finally
        {
            if (error is not null)
            {
                m_module.raw.BgcsInnoTextErrorRelease(error);
            }
        }
    }
}

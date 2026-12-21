using System;
using System.Buffers;
using System.Text;
using Inno.Native.UI;
using Inno.UI;

namespace Inno.Adapter.UI.RmlUi;

public sealed unsafe partial class RmlUiBackend
{
    /// <inheritdoc/>
    public UIElementSnapshot[]? ReadElements(
        int offset,
        int count
    ) {
        EnsureActive();
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 1000);
        var rows = new InnoUIRmlUiAdapterElementInfo[count];
        const int BYTE_LIMIT = 512 * 1024;
        byte[] bytes = ArrayPool<byte>.Shared.Rent(BYTE_LIMIT);
        try
        {
            Result result = default;
            BgcsInnoRmluiError* error = null;
            int written = 0;
            fixed (InnoUIRmlUiAdapterElementInfo* elements = rows)
            fixed (byte* strings = bytes)
            {
                CheckBridge(
                    m_module.raw.ReadElements(
                        m_runtime,
                        offset,
                        (InnoUIRmlUiAdapterElementInfoNative*)elements,
                        count,
                        strings,
                        BYTE_LIMIT,
                        &written,
                        &result,
                        &error
                    ),
                    error
                );
            }
            if (result == Result.BufferTooSmall) return null;
            ThrowIfFailed(result, "inspect UI layout");
            int cursor = 0;
            var page = new UIElementSnapshot[written];
            for (int i = 0; i < written; i++)
            {
                InnoUIRmlUiAdapterElementInfo row = rows[i];
                page[i] = new UIElementSnapshot(
                    m_generation | row.Context,
                    m_generation | row.Document,
                    offset + i,
                    row.Parent,
                    row.ViewportWidth,
                    row.ViewportHeight,
                    Read(row.IdLength),
                    Read(row.TagLength),
                    Read(row.TextLength),
                    row.Left,
                    row.Top,
                    row.Width,
                    row.Height,
                    row.Visible != 0,
                    row.Enabled != 0
                )
                {
                    value = Read(row.ValueLength),
                    focused = row.Focused != 0,
                    hit = row.Hit != 0
                };
            }
            return page;

            string Read(uint length)
            {
                string value = Encoding.UTF8.GetString(bytes, cursor, checked((int)length));
                cursor += (int)length;
                return value;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }
}

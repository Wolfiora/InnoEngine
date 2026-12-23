using System;
using Inno.Native.UI;

namespace Inno.Adapter.UI.RmlUi;

public sealed unsafe partial class RmlUiBackend
{
    private Result InvokeCloseDocument(
        ulong context,
        ulong document
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.CloseDocument(m_runtime, context, document, &result, &error), error);
        return result;
    }

    private Result InvokeCreateContext(
        string name,
        int width,
        int height,
        float density,
        ref ulong context
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        using var nameText = new RmlUiUtf8String(name);
        fixed (ulong* contextPointer = &context)
        {
            CheckBridge(
                m_module.raw.CreateContext(
                    m_runtime,
                    (sbyte*)nameText.pointer,
                    width,
                    height,
                    density,
                    contextPointer,
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeDestroyContext(ulong context)
    {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.DestroyContext(m_runtime, context, &result, &error), error);
        return result;
    }

    private Result InvokeHasElementAtPoint(
        ulong context,
        int x,
        int y,
        ref byte hit
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (byte* hitPointer = &hit)
        {
            CheckBridge(m_module.raw.HasElementAtPoint(m_runtime, context, x, y, hitPointer, &result, &error), error);
        }
        return result;
    }

    private Result InvokeHideDocument(
        ulong context,
        ulong document
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.HideDocument(m_runtime, context, document, &result, &error), error);
        return result;
    }

    private Result InvokeLoadDocument(
        ulong context,
        string markup,
        string sourceUrl,
        ref ulong document
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        using var markupText = new RmlUiUtf8String(markup);
        using var sourceUrlText = new RmlUiUtf8String(sourceUrl);
        fixed (ulong* documentPointer = &document)
        {
            CheckBridge(
                m_module.raw.LoadDocument(
                    m_runtime,
                    context,
                    (sbyte*)markupText.pointer,
                    (sbyte*)sourceUrlText.pointer,
                    documentPointer,
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeLoadFont(
        byte* data,
        ulong dataLength,
        byte* family,
        int style,
        int weight,
        byte fallback
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(
            m_module.raw.LoadFont(m_runtime, data, dataLength, (sbyte*)family, style, weight, fallback, &result, &error),
            error
        );
        return result;
    }

    private Result InvokeProcessKey(
        ulong context,
        int key,
        byte down,
        int modifiers
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.ProcessKey(m_runtime, context, key, down, modifiers, &result, &error), error);
        return result;
    }

    private Result InvokeProcessMouseButton(
        ulong context,
        int button,
        byte down,
        int modifiers
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(
            m_module.raw.ProcessMouseButton(m_runtime, context, button, down, modifiers, &result, &error),
            error
        );
        return result;
    }

    private Result InvokeProcessMouseMove(
        ulong context,
        int x,
        int y,
        int modifiers
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.ProcessMouseMove(m_runtime, context, x, y, modifiers, &result, &error), error);
        return result;
    }

    private Result InvokeProcessMouseWheel(
        ulong context,
        float x,
        float y,
        int modifiers
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.ProcessMouseWheel(m_runtime, context, x, y, modifiers, &result, &error), error);
        return result;
    }

    private Result InvokeProcessText(
        ulong context,
        byte* text
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.ProcessText(m_runtime, context, (sbyte*)text, &result, &error), error);
        return result;
    }

    private Result InvokeRegisterTexture(
        ulong context,
        ulong document,
        byte* source,
        int width,
        int height,
        byte* pixels,
        ulong pixelCapacity
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(
            m_module.raw.RegisterTexture(
                m_runtime,
                context,
                document,
                (sbyte*)source,
                width,
                height,
                pixels,
                pixelCapacity,
                &result,
                &error
            ),
            error
        );
        return result;
    }

    private Result InvokeSetAttribute(
        ulong context,
        ulong document,
        string elementID,
        string name,
        string value,
        ref byte changed
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        using var elementIDText = new RmlUiUtf8String(elementID);
        using var nameText = new RmlUiUtf8String(name);
        using var valueText = new RmlUiUtf8String(value);
        fixed (byte* changedPointer = &changed)
        {
            CheckBridge(
                m_module.raw.SetAttribute(
                    m_runtime,
                    context,
                    document,
                    (sbyte*)elementIDText.pointer,
                    (sbyte*)nameText.pointer,
                    (sbyte*)valueText.pointer,
                    changedPointer,
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeSetClass(
        ulong context,
        ulong document,
        string elementID,
        string className,
        byte active,
        ref byte changed
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        using var elementIDText = new RmlUiUtf8String(elementID);
        using var classNameText = new RmlUiUtf8String(className);
        fixed (byte* changedPointer = &changed)
        {
            CheckBridge(
                m_module.raw.SetClass(
                    m_runtime,
                    context,
                    document,
                    (sbyte*)elementIDText.pointer,
                    (sbyte*)classNameText.pointer,
                    active,
                    changedPointer,
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeSetInnerMarkup(
        ulong context,
        ulong document,
        string elementID,
        string markup,
        ref byte changed
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        using var elementIDText = new RmlUiUtf8String(elementID);
        using var markupText = new RmlUiUtf8String(markup);
        fixed (byte* changedPointer = &changed)
        {
            CheckBridge(
                m_module.raw.SetInnerMarkup(
                    m_runtime,
                    context,
                    document,
                    (sbyte*)elementIDText.pointer,
                    (sbyte*)markupText.pointer,
                    changedPointer,
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeSetViewport(
        ulong context,
        int width,
        int height,
        float density
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.SetViewport(m_runtime, context, width, height, density, &result, &error), error);
        return result;
    }

    private Result InvokeShowDocument(
        ulong context,
        ulong document
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.ShowDocument(m_runtime, context, document, &result, &error), error);
        return result;
    }

    private Result InvokeUpdate(ulong context)
    {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.Update(m_runtime, context, &result, &error), error);
        return result;
    }
}

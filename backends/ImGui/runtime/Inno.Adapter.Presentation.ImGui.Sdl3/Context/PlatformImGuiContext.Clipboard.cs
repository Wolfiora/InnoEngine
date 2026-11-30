using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Inno.Native.ImGui;
using Inno.Native.Sdl3;

using ImGuiNative = Inno.Native.ImGui.ImGui;

namespace Inno.Adapter.Presentation.ImGui;

/// <summary>
/// Routes clipboard operations through the SDL owner of this ImGui context.
/// </summary>
public sealed unsafe partial class PlatformImGuiContext
{
    private static readonly object CALLBACK_CONTEXT_SYNC = new();
    private static readonly Dictionary<nuint, PlatformImGuiContext> CALLBACK_CONTEXTS = [];

    private nint m_clipboardText;

    private sbyte* GetClipboardText()
    {
        ReleaseClipboardText();
        if (SDL.Raw.HasClipboardText() == 0)
        {
            return null;
        }
        // SDL transfers this allocation to the caller; retain it until the next request or context shutdown.
        m_clipboardText = (nint)SDL.Raw.GetClipboardText();
        return (sbyte*)m_clipboardText;
    }

    private void RegisterPlatformCallbacks()
    {
        lock (CALLBACK_CONTEXT_SYNC)
        {
            CALLBACK_CONTEXTS.Add((nuint)m_context, this);
        }
        ImGuiPlatformIO* platformIO = ImGuiNative.Raw.GetPlatformIO();
        platformIO->PlatformSetImeDataFn = &PlatformSetImeDataCallback;
        platformIO->PlatformGetClipboardTextFn = &PlatformGetClipboardTextCallback;
        platformIO->PlatformSetClipboardTextFn = &PlatformSetClipboardTextCallback;
    }

    private void UnregisterPlatformCallbacks()
    {
        ImGuiPlatformIO* platformIO = ImGuiNative.Raw.GetPlatformIO();
        platformIO->PlatformSetImeDataFn = null;
        ResetTextInputRequest();
        platformIO->PlatformGetClipboardTextFn = null;
        platformIO->PlatformSetClipboardTextFn = null;
        lock (CALLBACK_CONTEXT_SYNC)
        {
            nuint contextKey = (nuint)m_context;
            if (CALLBACK_CONTEXTS.GetValueOrDefault(contextKey) == this)
            {
                CALLBACK_CONTEXTS.Remove(contextKey);
            }
        }
        ReleaseClipboardText();
    }

    private void ReleaseClipboardText()
    {
        if (m_clipboardText == 0)
        {
            return;
        }
        SDL.Raw.Free((void*)m_clipboardText);
        m_clipboardText = 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static sbyte* PlatformGetClipboardTextCallback(ImGuiNativeContext* context)
    {
        try
        {
            PlatformImGuiContext? owner = FindCallbackContext(context);
            return owner is null ? null : owner.GetClipboardText();
        }
        catch (Exception)
        {
            // An exception must not unwind into native code. Null reports that no text is available.
            return null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PlatformSetClipboardTextCallback(
        ImGuiNativeContext* context,
        sbyte* text
    ) {
        try
        {
            if (text is not null && FindCallbackContext(context) is not null)
            {
                _ = SDL.Raw.SetClipboardText(text);
            }
        }
        catch (Exception)
        {
            // Exceptions must not cross Dear ImGui's unmanaged callback boundary.
        }
    }

    private static PlatformImGuiContext? FindCallbackContext(ImGuiNativeContext* context)
    {
        if (context is null)
        {
            return null;
        }
        lock (CALLBACK_CONTEXT_SYNC)
        {
            return CALLBACK_CONTEXTS.GetValueOrDefault((nuint)context);
        }
    }
}

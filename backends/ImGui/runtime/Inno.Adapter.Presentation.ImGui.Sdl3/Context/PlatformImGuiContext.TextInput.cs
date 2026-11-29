using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Native.ImGui;
using Inno.Platform;

namespace Inno.Adapter.Presentation.ImGui;

public sealed unsafe partial class PlatformImGuiContext
{
    /// <summary>
    /// Gets the focused control's copied text-entry request after frame rendering.
    /// The product host owns arbitration and native activation. Callback conversion failures are
    /// reported here on the managed owner thread rather than unwinding through native code.
    /// </summary>
    public PlatformTextInputRequest? textInputRequest
    {
        get
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (m_textInputFailure is { } failure) throw new InvalidOperationException(failure);
            return m_textInputRequest;
        }
    }

    private void SetTextInputRequest(
        uint control,
        uint windowID,
        TextInputArea area
    ) {
        if (m_textInputIdentity is null || m_textInputControl != control)
        {
            ResetTextInputRequest();
            m_textInputIdentity = new TextControlIdentity();
            m_textInputIdentities.Register(m_textInputIdentity);
            m_textInputControl = control;
        }
        m_textInputRequest = new PlatformTextInputRequest(windowID, m_textInputIdentity.identity.runtimeIdentity!.Value, area);
    }

    private void ResetTextInputRequest()
    {
        m_textInputRequest = null;
        if (m_textInputIdentity is null) return;
        m_textInputIdentities.Unregister(m_textInputIdentity);
        m_textInputIdentity = null;
        m_textInputControl = 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PlatformSetImeDataCallback(
        ImGuiNativeContext* context,
        ImGuiViewport* viewport,
        ImGuiPlatformImeData* data
    ) {
        PlatformImGuiContext? owner = FindCallbackContext(context);
        if (owner is null) return;
        try
        {
            owner.m_textInputFailure = null;
            if (data is null || viewport is null || data->WantTextInput == 0
                || !owner.TryGetWindowID(viewport->ID, out uint windowID)
            ) {
                owner.ResetTextInputRequest();
                return;
            }
            owner.SetTextInputRequest(
                context->ActiveId,
                windowID,
                new TextInputArea(
                    data->InputPos.X - viewport->Pos.X,
                    data->InputPos.Y - viewport->Pos.Y,
                    1f,
                    Math.Max(1f, data->InputLineHeight)
                )
            );
        }
        catch (Exception exception)
        {
            owner.m_textInputRequest = null;
            owner.m_textInputFailure = $"Presentation text-entry request failed: {exception.Message}";
        }
    }

    private sealed class TextControlIdentity : IdentityObject;
}

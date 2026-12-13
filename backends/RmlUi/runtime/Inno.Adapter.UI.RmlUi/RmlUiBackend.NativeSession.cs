using System;
using System.Runtime.InteropServices;
using Inno.Native.UI;

namespace Inno.Adapter.UI.RmlUi;

public sealed unsafe partial class RmlUiBackend
{
    private InnoUIRmlUiAdapterRuntime* InvokeCreateSession()
    {
        InnoUIRmlUiAdapterRuntime* runtime = null;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.CreateRuntime(&runtime, &error), error);
        return runtime;
    }

    private void InvokeDestroySession()
    {
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.DestroyRuntime(m_runtime, &error), error);
    }

    private void CheckBridge(
        int status,
        BgcsInnoRmluiError* error
    ) {
        if (status == 0 && error is null)
        {
            return;
        }
        try
        {
            string? message = error is null ? null : Marshal.PtrToStringUTF8((nint)m_module.raw.BgcsInnoRmluiErrorMessage(error));
            throw new InvalidOperationException(
                $"The UI bridge failed with status {status}: {message ?? "No native error text is available."}"
            );
        }
        finally
        {
            if (error is not null)
            {
                m_module.raw.BgcsInnoRmluiErrorRelease(error);
            }
        }
    }
}

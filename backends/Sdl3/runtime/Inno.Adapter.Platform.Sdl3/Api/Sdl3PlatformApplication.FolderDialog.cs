using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Adapter.Platform.Sdl3;

public sealed unsafe partial class Sdl3PlatformApplication
{
    private bool m_selectingFolder;

    /// <summary>
    /// Selects one directory before a product creates its Editor session or rendering device.
    /// </summary>
    /// <returns>
    /// The selected directory, or null when the user cancels. No project is created or modified.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// SDL reports a native dialog failure or the application is used outside its owner thread.
    /// </exception>
    public string? SelectFolder()
    {
        ValidateOwnerThread();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_selectingFolder || m_disposing)
        {
            throw new InvalidOperationException("Cannot open a folder dialog during another dialog or application shutdown.");
        }
        var request = new FolderRequest(windowOperations.text);
        Task<string?> result = request.completion.Task;
        GCHandle callbackOwner = GCHandle.Alloc(request);
        m_selectingFolder = true;
        try
        {
            m_api.Raw.ShowOpenFolderDialog(&Complete, (void*)GCHandle.ToIntPtr(callbackOwner), default, null, 0);
            Exception? pumpFailure = null;
            while (!result.IsCompleted)
            {
                if (pumpFailure is null)
                {
                    try
                    {
                        while (PollEvent(out _)) { }
                    }
                    catch (Exception failure)
                    {
                        // The native dialog still owns the callback until completion.
                        pumpFailure = failure;
                    }
                }
                else
                {
                    m_api.Raw.PumpEvents();
                }
                Thread.Sleep(10);
            }
            if (pumpFailure is not null)
            {
                throw new InvalidOperationException("Platform event processing failed while selecting a directory.", pumpFailure);
            }
            return result.GetAwaiter().GetResult();
        }
        finally
        {
            callbackOwner.Free();
            m_selectingFolder = false;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void Complete(
        void* userData,
        sbyte** files,
        int filter
    ) {
        FolderRequest request = (FolderRequest)GCHandle.FromIntPtr((nint)userData).Target!;
        TaskCompletionSource<string?> result = request.completion;
        try
        {
            if (files is null)
            {
                result.TrySetException(new InvalidOperationException(request.text.ReadError() ?? "The native folder dialog failed."));
            }
            else
            {
                result.TrySetResult(files[0] is null ? null : Marshal.PtrToStringUTF8((nint)files[0]));
            }
        }
        catch (Exception failure)
        {
            result.TrySetException(failure);
        }
    }

    private sealed class FolderRequest(Sdl3NativeText nativeText)
    {
        internal readonly Sdl3NativeText text = nativeText;
        internal readonly TaskCompletionSource<string?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

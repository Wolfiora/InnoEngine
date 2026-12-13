using System;
using Inno.Native.UI;

namespace Inno.Adapter.UI.RmlUi;

public sealed unsafe partial class RmlUiBackend
{
    private Result InvokeClearEvents(ulong context)
    {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.ClearEvents(m_runtime, context, &result, &error), error);
        return result;
    }

    private Result InvokeCopyCommands(
        ulong context,
        Span<InnoUIRmlUiAdapterDrawCommand> commands
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (InnoUIRmlUiAdapterDrawCommand* commandsPointer = commands)
        {
            CheckBridge(
                m_module.raw.CopyCommands(
                    m_runtime,
                    context,
                    (InnoUIRmlUiAdapterDrawCommandNative*)commandsPointer,
                    checked((ulong)commands.Length),
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeCopyEventTargetID(
        ulong context,
        ulong index,
        Span<byte> targetID
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (byte* targetIDPointer = targetID)
        {
            CheckBridge(
                m_module.raw.CopyEventTargetId(
                    m_runtime,
                    context,
                    index,
                    (sbyte*)targetIDPointer,
                    checked((ulong)targetID.Length),
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeCopyMeshIndices(
        ulong context,
        ulong mesh,
        Span<uint> indices
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (uint* indicesPointer = indices)
        {
            CheckBridge(
                m_module.raw.CopyMeshIndices(
                    m_runtime,
                    context,
                    mesh,
                    (uint*)indicesPointer,
                    checked((ulong)indices.Length),
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeCopyMeshVertices(
        ulong context,
        ulong mesh,
        Span<InnoUIRmlUiAdapterVertex> vertices
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (InnoUIRmlUiAdapterVertex* verticesPointer = vertices)
        {
            CheckBridge(
                m_module.raw.CopyMeshVertices(
                    m_runtime,
                    context,
                    mesh,
                    (InnoUIRmlUiAdapterVertexNative*)verticesPointer,
                    checked((ulong)vertices.Length),
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeCopyReleasedMeshes(
        ulong context,
        Span<ulong> meshes
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (ulong* meshesPointer = meshes)
        {
            CheckBridge(
                m_module.raw.CopyReleasedMeshes(
                    m_runtime,
                    context,
                    (ulong*)meshesPointer,
                    checked((ulong)meshes.Length),
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeCopyReleasedTextures(
        ulong context,
        Span<ulong> textures
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (ulong* texturesPointer = textures)
        {
            CheckBridge(
                m_module.raw.CopyReleasedTextures(
                    m_runtime,
                    context,
                    (ulong*)texturesPointer,
                    checked((ulong)textures.Length),
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeCopyTexturePixels(
        ulong context,
        ulong texture,
        Span<byte> pixels
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (byte* pixelsPointer = pixels)
        {
            CheckBridge(
                m_module.raw.CopyTexturePixels(
                    m_runtime,
                    context,
                    texture,
                    (byte*)pixelsPointer,
                    checked((ulong)pixels.Length),
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeFinishFrame(ulong context)
    {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        CheckBridge(m_module.raw.FinishFrame(m_runtime, context, &result, &error), error);
        return result;
    }

    private Result InvokeGetEventCount(
        ulong context,
        ref ulong count
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (ulong* countPointer = &count)
        {
            CheckBridge(m_module.raw.GetEventCount(m_runtime, context, countPointer, &result, &error), error);
        }
        return result;
    }

    private Result InvokeGetEventInfo(
        ulong context,
        ulong index,
        ref InnoUIRmlUiAdapterEventInfo eventInfo
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (InnoUIRmlUiAdapterEventInfo* eventInfoPointer = &eventInfo)
        {
            CheckBridge(
                m_module.raw.GetEventInfo(
                    m_runtime,
                    context,
                    index,
                    (InnoUIRmlUiAdapterEventInfoNative*)eventInfoPointer,
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeGetMeshInfo(
        ulong context,
        ulong index,
        ref InnoUIRmlUiAdapterMeshInfo mesh
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (InnoUIRmlUiAdapterMeshInfo* meshPointer = &mesh)
        {
            CheckBridge(
                m_module.raw.GetMeshInfo(
                    m_runtime,
                    context,
                    index,
                    (InnoUIRmlUiAdapterMeshInfoNative*)meshPointer,
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeGetTextureInfo(
        ulong context,
        ulong index,
        ref InnoUIRmlUiAdapterTextureInfo texture
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (InnoUIRmlUiAdapterTextureInfo* texturePointer = &texture)
        {
            CheckBridge(
                m_module.raw.GetTextureInfo(
                    m_runtime,
                    context,
                    index,
                    (InnoUIRmlUiAdapterTextureInfoNative*)texturePointer,
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }

    private Result InvokeRender(
        ulong context,
        ref InnoUIRmlUiAdapterFrameInfo frame
    ) {
        Result result = default;
        BgcsInnoRmluiError* error = null;
        fixed (InnoUIRmlUiAdapterFrameInfo* framePointer = &frame)
        {
            CheckBridge(
                m_module.raw.Render(
                    m_runtime,
                    context,
                    (InnoUIRmlUiAdapterFrameInfoNative*)framePointer,
                    &result,
                    &error
                ),
                error
            );
        }
        return result;
    }
}

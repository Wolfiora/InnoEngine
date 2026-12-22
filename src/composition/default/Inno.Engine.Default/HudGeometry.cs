using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Inno.Rendering;
using Inno.Rendering.Runtime;
using Inno.UI;
using Inno.UI.Runtime;

namespace Inno.Engine.Default;

internal sealed class HudGeometry : IUICompositionAdmission
{
    private const int STRIDE = 20;

    private readonly Dictionary<UIMeshHandle, Mesh> m_meshes = [];
    private readonly Dictionary<UITextureHandle, Image> m_images = [];
    private readonly HashSet<RenderPersistentResourceID> m_acquired = [];
    private readonly string m_prefix = $"hud.{Guid.NewGuid():N}";
    private readonly Image m_white = new(1, 1, [255, 255, 255, 255], 1);
    private IRenderResourceService? m_resources;
    private long m_revision;

    /// <inheritdoc/>
    public void Submit(UICompositionSubmission submission)
    {
        UIRenderFrame frame = submission.frame;
        foreach (UIMeshUpdate update in frame.meshUpdates)
        {
            m_meshes[update.mesh] = new Mesh(update);
        }
        foreach (UITextureUpdate update in frame.textureUpdates)
        {
            byte[] data = update.pixels.ToArray();
            for (int offset = 0; offset < data.Length; offset += 4)
            {
                Span<byte> pixel = data.AsSpan(offset, 4);
                BinaryPrimitives.WriteUInt32LittleEndian(pixel, Straight(BinaryPrimitives.ReadUInt32LittleEndian(pixel)));
            }
            m_images[update.texture] = new Image(update.width, update.height, data, ++m_revision);
        }
        foreach (UIMeshHandle mesh in frame.releasedMeshes)
        {
            m_meshes.Remove(mesh);
            Release(new RenderPersistentResourceID($"{m_prefix}.vertices.{mesh.value}"));
            Release(new RenderPersistentResourceID($"{m_prefix}.indices.{mesh.value}"));
        }
        foreach (UITextureHandle texture in frame.releasedTextures)
        {
            m_images.Remove(texture);
            Release(new RenderPersistentResourceID($"{m_prefix}.image.{texture.value}"));
        }
    }

    /// <inheritdoc/>
    public void Retire(UICompositionRetirement retirement)
    {
        Detach();
        m_meshes.Clear();
        m_images.Clear();
    }

    internal void Detach()
    {
        foreach (RenderPersistentResourceID id in m_acquired)
        {
            m_resources!.Release(id);
        }
        m_acquired.Clear();
        m_resources = null;
    }

    internal List<RenderOverlayDraw> Prepare(
        UIRenderFrame frame,
        IRenderResourceService resources,
        RenderViewport viewport
    ) {
        m_resources = resources;
        var draws = new List<RenderOverlayDraw>(frame.commands.Count);
        foreach (UIDrawCommand command in frame.commands)
        {
            RenderViewport clip = viewport;
            if (command.scissorEnabled)
            {
                UIClipRectangle rect = command.scissor;
                int x = Math.Max(0, rect.x);
                int y = Math.Max(0, rect.y);
                int right = Math.Min(viewport.width, checked(rect.x + rect.width));
                int bottom = Math.Min(viewport.height, checked(rect.y + rect.height));
                if (right <= x || bottom <= y) continue;
                clip = new RenderViewport(x, y, right - x, bottom - y);
            }

            Mesh mesh = m_meshes[command.mesh];
            if (mesh.viewport != viewport)
            {
                mesh.Encode(viewport, ++m_revision);
            }
            Image image = command.texture.isValid ? m_images[command.texture] : m_white;
            var vertexID = new RenderPersistentResourceID($"{m_prefix}.vertices.{command.mesh.value}");
            var indexID = new RenderPersistentResourceID($"{m_prefix}.indices.{command.mesh.value}");
            var imageID = new RenderPersistentResourceID($"{m_prefix}.image.{command.texture.value}");
            m_acquired.Add(vertexID);
            m_acquired.Add(indexID);
            m_acquired.Add(imageID);
            draws.Add(
                new RenderOverlayDraw(
                    resources.AcquireBuffer(vertexID, mesh.revision, mesh.vertexLayout, mesh.vertices, vertexID.value),
                    resources.AcquireBuffer(indexID, mesh.revision, mesh.indexLayout, mesh.indices, indexID.value),
                    mesh.indexCount,
                    resources.AcquireTexture(imageID, image.revision, image.descriptor, image.data, imageID.value),
                    clip
                )
            );
        }
        return draws;
    }

    private void Release(RenderPersistentResourceID id)
    {
        if (m_acquired.Remove(id)) m_resources!.Release(id);
    }

    // Both the vertex tint and the texture enter the shared compositor as straight sRGB.
    private static uint Straight(uint color)
    {
        uint alpha = color >> 24;
        if (alpha is 0 or 255) return color;
        uint Channel(int shift) => Math.Min(255u, (((color >> shift) & 255u) * 255u + alpha / 2u) / alpha);
        return Channel(0) | (Channel(8) << 8) | (Channel(16) << 16) | (alpha << 24);
    }

    private sealed class Image(
        int width,
        int height,
        byte[] pixels,
        long version
    ) {
        internal long revision { get; } = version;

        internal RenderTextureDescriptor descriptor { get; } = new(
            width,
            height,
            RenderTextureFormat.RGBA8Srgb,
            RenderTextureUsage.Sampled
        );

        internal RenderTextureSubresourceData[] data { get; } = [new RenderTextureSubresourceData(0, 0, pixels)];
    }

    private sealed class Mesh(UIMeshUpdate source)
    {
        internal RenderViewport viewport { get; private set; }
        internal long revision { get; private set; }
        internal byte[] vertices { get; } = new byte[checked(source.vertices.Count * STRIDE)];
        internal byte[] indices { get; } = new byte[checked(source.indices.Count * sizeof(uint))];
        internal int indexCount => source.indices.Count;

        internal PersistentBufferDescriptor vertexLayout { get; } = new(
            new RenderBufferDescriptor(source.vertices.Count, STRIDE, RenderBufferUsage.Vertex),
            RenderOverlayDraw.vertexLayout
        );

        internal PersistentBufferDescriptor indexLayout { get; } = new(
            new RenderBufferDescriptor(source.indices.Count, sizeof(uint), RenderBufferUsage.Index),
            indexFormat: RenderIndexFormat.UInt32
        );

        internal void Encode(
            RenderViewport area,
            long version
        ) {
            for (int index = 0; index < source.vertices.Count; index++)
            {
                UIVertex vertex = source.vertices[index];
                Span<byte> target = vertices.AsSpan(index * STRIDE, STRIDE);
                BinaryPrimitives.WriteSingleLittleEndian(target, 2f * vertex.x / area.width - 1f);
                BinaryPrimitives.WriteSingleLittleEndian(target[4..], 1f - 2f * vertex.y / area.height);
                BinaryPrimitives.WriteSingleLittleEndian(target[8..], vertex.u);
                BinaryPrimitives.WriteSingleLittleEndian(target[12..], vertex.v);
                BinaryPrimitives.WriteUInt32LittleEndian(target[16..], Straight(vertex.color));
            }
            for (int index = 0; index < source.indices.Count; index++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(indices.AsSpan(index * sizeof(uint)), source.indices[index]);
            }
            viewport = area;
            revision = version;
        }
    }
}

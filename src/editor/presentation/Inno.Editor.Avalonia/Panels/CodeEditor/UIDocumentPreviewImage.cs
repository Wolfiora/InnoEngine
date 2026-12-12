using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Inno.UI;

namespace Inno.Editor.Avalonia;

internal static class UIDocumentPreviewImage
{
    internal static Bitmap Render(
        UIRenderFrame frame,
        int width,
        int height
    ) {
        using var output = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.Transparent);

        Dictionary<UIMeshHandle, UIMeshUpdate> meshes = frame.meshUpdates.ToDictionary(static update => update.mesh);
        Dictionary<UITextureHandle, UITextureUpdate> textures = frame.textureUpdates.ToDictionary(static update => update.texture);
        Dictionary<UITextureHandle, SKBitmap> bitmaps = [];
        try
        {
            foreach (UIDrawCommand command in frame.commands)
            {
                UIMeshUpdate mesh = meshes[command.mesh];
                SKBitmap? bitmap = null;
                if (command.texture.isValid && !bitmaps.TryGetValue(command.texture, out bitmap))
                {
                    UITextureUpdate update = textures[command.texture];
                    bitmap = new SKBitmap(new SKImageInfo(update.width, update.height, SKColorType.Rgba8888, SKAlphaType.Premul));
                    bitmaps.Add(command.texture, bitmap);
                    Marshal.Copy(update.pixels.ToArray(), 0, bitmap.GetPixels(), update.pixels.Length);
                }
                Draw(canvas, command, mesh, bitmap);
            }
            using var encoded = new MemoryStream();
            if (!output.Encode(encoded, SKEncodedImageFormat.Png, 100))
            {
                throw new InvalidOperationException("Could not encode the captured UI preview.");
            }
            encoded.Position = 0;
            return new Bitmap(encoded);
        }
        finally
        {
            foreach (SKBitmap bitmap in bitmaps.Values)
            {
                bitmap.Dispose();
            }
        }
    }

    private static void Draw(
        SKCanvas canvas,
        UIDrawCommand command,
        UIMeshUpdate mesh,
        SKBitmap? bitmap
    ) {
        // Expand indices because Skia's indexed vertices are limited to 16-bit indices.
        var points = new SKPoint[mesh.indices.Count];
        var colors = new SKColor[mesh.indices.Count];
        SKPoint[]? coordinates = bitmap is null ? null : new SKPoint[mesh.indices.Count];
        for (int i = 0; i < mesh.indices.Count; i++)
        {
            UIVertex vertex = mesh.vertices[(int)mesh.indices[i]];
            points[i] = new SKPoint(vertex.x, vertex.y);
            colors[i] = StraightColor(vertex.color);
            if (coordinates is not null && bitmap is not null)
            {
                coordinates[i] = new SKPoint(vertex.u * bitmap.Width, vertex.v * bitmap.Height);
            }
        }
        using SKShader? shader = bitmap?.ToShader(
            SKShaderTileMode.Clamp,
            SKShaderTileMode.Clamp,
            new SKSamplingOptions(SKFilterMode.Linear)
        );
        using var paint = new SKPaint { Shader = shader, Color = SKColors.White };
        using SKVertices vertices = coordinates is null
                                    ? SKVertices.CreateCopy(SKVertexMode.Triangles, points, colors)
                                    : SKVertices.CreateCopy(SKVertexMode.Triangles, points, coordinates, colors);
        canvas.Save();
        if (command.scissorEnabled)
        {
            UIClipRectangle clip = command.scissor;
            canvas.ClipRect(SKRect.Create(clip.x, clip.y, clip.width, clip.height));
        }
        // Skia modulates vertex colors with the shader or the opaque white paint on untextured draws.
        canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
        canvas.Restore();
    }

    private static SKColor StraightColor(uint premultiplied)
    {
        byte alpha = (byte)(premultiplied >> 24);
        if (alpha == 0)
        {
            return SKColors.Transparent;
        }

        return new SKColor(
            Unpremultiply(premultiplied, alpha),
            Unpremultiply(premultiplied >> 8, alpha),
            Unpremultiply(premultiplied >> 16, alpha),
            alpha
        );
    }

    private static byte Unpremultiply(
        uint channel,
        byte alpha
    ) => (byte)Math.Min(255u, ((channel & 255u) * 255u + alpha / 2u) / alpha);
}

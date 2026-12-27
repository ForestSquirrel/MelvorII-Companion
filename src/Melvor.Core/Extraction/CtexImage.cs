// SPDX-License-Identifier: MIT
namespace Melvor.Core.Extraction;

/// <summary>Pulls the embedded PNG/WebP out of a Godot 4 CompressedTexture2D (.ctex, "GST2").</summary>
public static class CtexImage
{
    private const int DataFormatPng = 1;
    private const int DataFormatWebp = 2;

    /// <returns>(extension, bytes) or null when the texture is GPU-compressed (not supported).</returns>
    public static (string Extension, ReadOnlyMemory<byte> Data)? Extract(byte[] ctex)
    {
        if (ctex.Length < 56 || ctex[0] != 'G' || ctex[1] != 'S' || ctex[2] != 'T' || ctex[3] != '2')
            return null;
        // Header: magic, version, width, height, flags, mipmap limit, 3 reserved = 36 bytes.
        // Image: data format u32, width u16, height u16, mipmaps u32, image format u32, then size u32 + data.
        int dataFormat = BitConverter.ToInt32(ctex, 36);
        if (dataFormat != DataFormatPng && dataFormat != DataFormatWebp)
            return null;
        int size = BitConverter.ToInt32(ctex, 52);
        if (size <= 0 || 56 + size > ctex.Length)
            return null;
        return (dataFormat == DataFormatPng ? ".png" : ".webp", ctex.AsMemory(56, size));
    }
}

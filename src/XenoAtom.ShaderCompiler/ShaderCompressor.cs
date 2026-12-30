// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.IO;
using System.IO.Compression;

namespace XenoAtom.ShaderCompiler;

/// <summary>
/// Compresses the SPIR-V of a shader.
/// </summary>
internal static class ShaderCompressor
{
    // The levels above don't make a SPIR-V binary smaller, and take more time
    private const int ZstandardQuality = 19;

    public static byte[] Compress(ReadOnlySpan<byte> spv, ShaderCompression compression)
    {
        switch (compression)
        {
            case ShaderCompression.Zstandard:
                var buffer = new byte[checked((int)ZstandardEncoder.GetMaxCompressedLength(spv.Length))];
                // With 0, the size of the window follows the quality and the length of the input
                if (!ZstandardEncoder.TryCompress(spv, buffer, out var length, ZstandardQuality, 0))
                {
                    throw new InvalidOperationException("Unable to compress the shader with zstd");
                }
                return buffer.AsSpan(0, length).ToArray();
            case ShaderCompression.GZip:
                var stream = new MemoryStream();
                using (var gzipStream = new GZipStream(stream, CompressionLevel.SmallestSize, true))
                {
                    gzipStream.Write(spv);
                }
                return stream.ToArray();
            default:
                throw new ArgumentOutOfRangeException(nameof(compression), compression, "The compression must be Zstandard or GZip");
        }
    }
}

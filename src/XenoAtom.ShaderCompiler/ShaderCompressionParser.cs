// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.ShaderCompiler
{
    /// <summary>
    /// Parses the option `compression`, shared by the compiler, the MSBuild tasks and the source generator.
    /// </summary>
    internal static class ShaderCompressionParser
    {
        public const string ValidValues = "true, zstd, gzip, false";

        /// <summary>
        /// Tries to parse a compression. The value `true` only turns it on, and selects the default method.
        /// </summary>
        public static bool TryParse(string value, out ShaderCompression compression)
        {
            value = value.Trim();
            if (Is("true") || Is("zstd"))
            {
                compression = ShaderCompression.Zstandard;
                return true;
            }

            if (Is("gzip"))
            {
                compression = ShaderCompression.GZip;
                return true;
            }

            compression = ShaderCompression.None;
            return Is("false");

            bool Is(string name) => string.Equals(value, name, StringComparison.OrdinalIgnoreCase);
        }
    }
}

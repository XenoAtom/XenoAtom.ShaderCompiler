// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.ShaderCompiler
{
    /// <summary>
    /// Defines how the SPIR-V of a shader is compressed when it is embedded in C#. The other kinds of output are not compressed.
    /// </summary>
#if SHADER_COMPILER_RUNTIME
    public
#else
    internal
#endif
    enum ShaderCompression
    {
        /// <summary>
        /// The SPIR-V is not compressed.
        /// </summary>
        None = 0,

        /// <summary>
        /// The SPIR-V is compressed with Zstandard. The generated C# code requires .NET 11 or later.
        /// </summary>
        Zstandard = 1,

        /// <summary>
        /// The SPIR-V is compressed with gzip. The generated C# code works with any target framework.
        /// </summary>
        GZip = 2
    }
}

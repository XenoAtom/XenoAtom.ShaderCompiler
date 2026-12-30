// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.ShaderCompiler.Tests;

/// <summary>
/// The valid values that the compiler and the MSBuild task must both name in the error of an option.
/// </summary>
internal static class ValidOptionValues
{
    public const string OutputKind = "content, csharp, tar, tar.gz";
    public const string SourceLanguage = "glsl, hlsl";
    public const string TargetEnv = "opengl, opengl4.5, vulkan, vulkan1.0, vulkan1.1, vulkan1.2, vulkan1.3, vulkan1.4";
    public const string TargetSpv = "spv1.0, spv1.1, spv1.2, spv1.3, spv1.4, spv1.5, spv1.6";
    public const string ShaderStage = "anyhit, callable, closesthit, compute, fragment, geometry, intersection, miss, raygen, tesscontrol, tesseval, vertex";
    public const string Compression = "true, zstd, gzip, false";
}

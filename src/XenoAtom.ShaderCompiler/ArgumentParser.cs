// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using static XenoAtom.Interop.libshaderc;

namespace XenoAtom.ShaderCompiler;

/// <summary>
/// Internal class used for parsing command-line/Json properties.
/// </summary>
internal static class ArgumentParser
{
    private static readonly Dictionary<string, shaderc_env_version> EnvVersionMap = new(StringComparer.Ordinal)
    {
        { "vulkan", shaderc_env_version.shaderc_env_version_vulkan_1_0 },
        { "vulkan1.0", shaderc_env_version.shaderc_env_version_vulkan_1_0 },
        { "vulkan1.1", shaderc_env_version.shaderc_env_version_vulkan_1_1 },
        { "vulkan1.2", shaderc_env_version.shaderc_env_version_vulkan_1_2 },
        { "vulkan1.3", shaderc_env_version.shaderc_env_version_vulkan_1_3 },
        { "vulkan1.4", shaderc_env_version.shaderc_env_version_vulkan_1_4 },
        { "opengl", shaderc_env_version.shaderc_env_version_opengl_4_5 },
        { "opengl4.5", shaderc_env_version.shaderc_env_version_opengl_4_5 },
    };

    private static readonly Dictionary<string, shaderc_spirv_version> SpirvVersionMap = new(StringComparer.Ordinal)
    {
        { "spv1.0", shaderc_spirv_version.shaderc_spirv_version_1_0 },
        { "spv1.1", shaderc_spirv_version.shaderc_spirv_version_1_1 },
        { "spv1.2", shaderc_spirv_version.shaderc_spirv_version_1_2 },
        { "spv1.3", shaderc_spirv_version.shaderc_spirv_version_1_3 },
        { "spv1.4", shaderc_spirv_version.shaderc_spirv_version_1_4 },
        { "spv1.5", shaderc_spirv_version.shaderc_spirv_version_1_5 },
        { "spv1.6", shaderc_spirv_version.shaderc_spirv_version_1_6},
    };

    private static readonly Dictionary<string, shaderc_shader_kind> ShaderKindMap = new(StringComparer.Ordinal)
    {
        { "vertex", shaderc_shader_kind.shaderc_vertex_shader },
        { "fragment", shaderc_shader_kind.shaderc_fragment_shader },
        { "compute", shaderc_shader_kind.shaderc_compute_shader },
        { "geometry", shaderc_shader_kind.shaderc_geometry_shader },
        { "tesscontrol", shaderc_shader_kind.shaderc_tess_control_shader },
        { "tesseval", shaderc_shader_kind.shaderc_tess_evaluation_shader },
        { "raygen", shaderc_shader_kind.shaderc_raygen_shader },
        { "anyhit", shaderc_shader_kind.shaderc_anyhit_shader },
        { "closesthit", shaderc_shader_kind.shaderc_closesthit_shader },
        { "miss", shaderc_shader_kind.shaderc_miss_shader },
        { "intersection", shaderc_shader_kind.shaderc_intersection_shader },
        { "callable", shaderc_shader_kind.shaderc_callable_shader },
    };

    private static readonly Dictionary<string, shaderc_source_language> SourceLanguageMap = new(StringComparer.Ordinal)
    {
        { "glsl", shaderc_source_language.shaderc_source_language_glsl },
        { "hlsl", shaderc_source_language.shaderc_source_language_hlsl },
    };

    private static readonly Dictionary<string, ShaderCompilerMode> CompilerModeMap = new(StringComparer.Ordinal)
    {
        { "default", ShaderCompilerMode.Default },
        { "preprocessor-and-compile", ShaderCompilerMode.PreprocessorAndCompile },
        { "preprocessor-only", ShaderCompilerMode.PreprocessorOnly },
        { "preprocessor-compile-and-disassemble", ShaderCompilerMode.PreprocessorCompileAndDisassemble },
    };

    private static readonly Dictionary<string, ShaderOutputKind> OutputKindMap = new(StringComparer.Ordinal)
    {
        { "csharp", ShaderOutputKind.CSharp },
        { "tar", ShaderOutputKind.Tar },
        { "tar.gz", ShaderOutputKind.TarGz },
        { "content", ShaderOutputKind.Content },
    };

    public static string[] TargetEnvValues => EnvVersionMap.Keys.Order(StringComparer.Ordinal).ToArray();

    public static string[] TargetSpvValues => SpirvVersionMap.Keys.Order(StringComparer.Ordinal).ToArray();

    public static string[] ShaderKindValues => ShaderKindMap.Keys.Order(StringComparer.Ordinal).ToArray();

    public static string[] SourceLanguageValues => SourceLanguageMap.Keys.Order(StringComparer.Ordinal).ToArray();

    // The name of the option is for the error, which `getException` creates from a message and this name

    public static shaderc_env_version ParseTargetEnv(string value, string option, Func<string, string, Exception> getException)
        => Parse(EnvVersionMap, value, option, getException);

    public static shaderc_spirv_version ParseTargetSpv(string value, string option, Func<string, string, Exception> getException)
        => Parse(SpirvVersionMap, value, option, getException);

    public static shaderc_shader_kind ParseShaderStage(string value, string option, Func<string, string, Exception> getException)
        => Parse(ShaderKindMap, value, option, getException);

    public static shaderc_source_language ParseSourceLanguage(string value, string option, Func<string, string, Exception> getException)
        => Parse(SourceLanguageMap, value, option, getException);

    public static ShaderCompilerMode ParseCompilerMode(string value, string option, Func<string, string, Exception> getException)
        => Parse(CompilerModeMap, value, option, getException);

    public static ShaderOutputKind ParseOutputKind(string value, string option, Func<string, string, Exception> getException)
        => Parse(OutputKindMap, value, option, getException);

    public static ShaderCompression ParseCompression(string value, string option, Func<string, string, Exception> getException)
        => ShaderCompressionParser.TryParse(value, out var compression) ? compression : throw GetInvalidValueException(value, option, ShaderCompressionParser.ValidValues, getException);

    public static shaderc_optimization_level? ParseOptimizationLevel(string optimizationLevel)
    {
        return optimizationLevel switch
        {
            "O0" => shaderc_optimization_level.shaderc_optimization_level_zero,
            "Os" => shaderc_optimization_level.shaderc_optimization_level_size,
            "O" => shaderc_optimization_level.shaderc_optimization_level_performance,
            _ => shaderc_optimization_level.shaderc_optimization_level_performance,
        };
    }

    private static T Parse<T>(Dictionary<string, T> map, string value, string option, Func<string, string, Exception> getException)
        => map.TryGetValue(value, out var result) ? result : throw GetInvalidValueException(value, option, string.Join(", ", map.Keys.Order(StringComparer.Ordinal)), getException);

    private static Exception GetInvalidValueException(string value, string option, string validValues, Func<string, string, Exception> getException)
        => getException($"Invalid value `{value}` of the option `{option}`. Valid values are: {validValues}.", option);
}

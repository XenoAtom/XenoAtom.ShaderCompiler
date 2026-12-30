// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

// ReSharper disable InconsistentNaming
namespace XenoAtom.ShaderCompiler
{
    internal static class ShaderCompilerConstants
    {
        public const string ShaderCompilerTrackingName = "ShaderCompileFilesProvider";

        /// <summary>
        /// The prefix, in a deps file, of a file that did not exist when an include was searched, and that would be used instead if it existed.
        /// The last line contains only this prefix.
        /// </summary>
        public const char DepsMissingFilePrefix = '!';

        /// <summary>
        /// The code of the MSBuild warnings reported for the warnings of shaderc, which don't have any code.
        /// </summary>
        public const string WarningCode = "XSC0001";

        /// <summary>
        /// The environment variable set by the MSBuild task to receive the output of the compiler in UTF-8 instead of the code page of the console.
        /// </summary>
        public const string Utf8OutputEnvironmentVariable = "XENOATOM_SHADERCOMPILER_UTF8_OUTPUT";

        // Internal option
        public const string ShaderCompilerGlobalOption_test_empty_source_generator = nameof(ShaderCompilerGlobalOption_test_empty_source_generator);

        // Item Metadata
        public const string ShaderCompile_PathDeps = nameof(ShaderCompile_PathDeps);
        public const string ShaderCompile_SourceFile = nameof(ShaderCompile_SourceFile);
        public const string ShaderCompile_SourceGenerator = nameof(ShaderCompile_SourceGenerator);
        public const string ShaderCompile_RelativePath = nameof(ShaderCompile_RelativePath);
        public const string ShaderCompile_RelativePathCSharp = nameof(ShaderCompile_RelativePathCSharp);
        public const string ShaderCompile_IncludeDependencies = nameof(ShaderCompile_IncludeDependencies);

        // Global options
        public const string ShaderCompilerGlobalOption_root_namespace = "root-namespace";
        public const string ShaderCompilerGlobalOption_class_name = "class-name";

        // Global and Per file options
        public const string ShaderCompilerOption_description = "description";
        public const string ShaderCompilerOption_output_kind = "output-kind";
        public const string ShaderCompilerOption_entry_point = "entry-point";
        public const string ShaderCompilerOption_source_language = "source-language";
        public const string ShaderCompilerOption_optimization_level = "optimization-level";
        public const string ShaderCompilerOption_invert_y = "invert-y";
        public const string ShaderCompilerOption_target_env = "target-env";
        public const string ShaderCompilerOption_shader_stage = "shader-stage";
        public const string ShaderCompilerOption_target_spv = "target-spv";
        public const string ShaderCompilerOption_generate_debug = "generate-debug";
        public const string ShaderCompilerOption_hlsl_16bit_types = "hlsl-16bit-types";
        public const string ShaderCompilerOption_hlsl_offsets = "hlsl-offsets";
        public const string ShaderCompilerOption_hlsl_functionality1 = "hlsl-functionality1";
        public const string ShaderCompilerOption_auto_map_locations = "auto-map-locations";
        public const string ShaderCompilerOption_auto_bind_uniforms = "auto-bind-uniforms";
        public const string ShaderCompilerOption_hlsl_iomap = "hlsl-iomap";
        public const string ShaderCompilerOption_defines = "defines";
        public const string ShaderCompilerOption_compression = "compression";
    }
}
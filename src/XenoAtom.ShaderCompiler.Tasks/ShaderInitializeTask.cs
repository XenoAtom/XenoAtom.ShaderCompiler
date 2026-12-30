// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json.Serialization;
using System.Text.Json;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using System.Text;

namespace XenoAtom.ShaderCompiler.Tasks
{
    public class ShaderInitializeTask : Task
    {
        [Required]
        public string? CacheDirectory { get; set; }

        [Required]
        public string? CacheCSharpDirectory { get; set; }

        [Required]
        public string? BatchFile { get; set; }

        [Required]
        public ITaskItem[]? InputShaderFiles { get; set; }

        /// <summary>
        /// The file created by <see cref="ShaderCompileTask"/> when the outputs are up-to-date. It is deleted if an output is missing, or if a new file hides an include.
        /// </summary>
        public string? ShaderCompilerOutputMarkerFile { get; set; }

        public ITaskItem[]? ShaderCompilerGlobalOption_include_directory { get; set; }

        public string? ShaderCompilerGlobalOption_root_namespace { get; set; }

        public string? ShaderCompilerGlobalOption_class_name { get; set; }

        public bool ShaderCompilerGlobalOption_generate_hlsl_tools_config { get; set; }

        public string? ShaderCompilerGlobalOption_hlsl_tools_config_file_path { get; set; }
        
        public string? ShaderCompilerOption_output_kind { get; set; }
        
        public string? ShaderCompilerOption_entry_point { get; set;}

        public string? ShaderCompilerOption_source_language { get; set;}

        public string? ShaderCompilerOption_optimization_level { get; set;}

        public string? ShaderCompilerOption_invert_y { get; set;}

        public string? ShaderCompilerOption_target_env { get; set;}

        public string? ShaderCompilerOption_shader_stage { get; set;}

        public string? ShaderCompilerOption_target_spv { get; set;}

        public string? ShaderCompilerOption_generate_debug { get; set;}

        public string? ShaderCompilerOption_hlsl_16bit_types { get; set;}

        public string? ShaderCompilerOption_hlsl_offsets { get; set;}

        public string? ShaderCompilerOption_hlsl_functionality1 { get; set;}

        public string? ShaderCompilerOption_auto_map_locations { get; set;}

        public string? ShaderCompilerOption_auto_bind_uniforms { get; set;}

        public string? ShaderCompilerOption_hlsl_iomap { get; set;}

        public string? ShaderCompilerOption_defines { get; set; }

        public string? ShaderCompilerOption_compression { get; set; }

        /// <summary>
        /// The target framework of the project that compiles the generated C# code (e.g. `.NETCoreApp,Version=v11.0`).
        /// </summary>
        public string? TargetFrameworkMoniker { get; set; }
        
        [Output]
        public ITaskItem[]? OutputCompiledShaders { get; set; }

        [Output]
        public ITaskItem[]? ContentFiles { get; set; }

        public override bool Execute()
        {
            var cacheDirectory = CacheDirectory!;

            if (!Directory.Exists(cacheDirectory))
            {
                Directory.CreateDirectory(cacheDirectory);
            }

            var batchFile = BatchFile;
            if (string.IsNullOrEmpty(batchFile))
            {
                Log.LogError($"BatchFile is not set for task {nameof(ShaderInitializeTask)}");
                return false;
            }
            
            var parentDirectoryBatchFile = Path.GetDirectoryName(batchFile);
            if (!string.IsNullOrEmpty(parentDirectoryBatchFile) && !Directory.Exists(parentDirectoryBatchFile))
            {
                Directory.CreateDirectory(parentDirectoryBatchFile);
            }

            var outputTasks = new ITaskItem[InputShaderFiles!.Length];

            var shaderGlobalOptions = new JsonShaderGlobalOptions
            {
                CacheDirectory = cacheDirectory,
                CacheCSharpDirectory = CacheCSharpDirectory,
                GenerateDepsFile = true,
                Incremental = true,
                // The compiler must know it: otherwise the shader would be up-to-date, without any warning, in the build that follows the one that fails
                WarningsAsErrors = BuildEngine is IBuildEngine8 buildEngine && buildEngine.ShouldTreatWarningAsError(ShaderCompilerConstants.WarningCode),
                CompilerVersion = typeof(ShaderInitializeTask).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,

                RootNamespace = ToStringOpt(ShaderCompilerGlobalOption_root_namespace),
                ClassName = ToStringOpt(ShaderCompilerGlobalOption_class_name),
                OutputKind = ToStringOpt(ShaderCompilerOption_output_kind),
                
                EntryPoint = ToStringOpt(ShaderCompilerOption_entry_point),
                SourceLanguage = ToStringOpt(ShaderCompilerOption_source_language),
                OptimizationLevel = ToStringOpt(ShaderCompilerOption_optimization_level),
                InvertY = ToBool(ShaderCompilerOption_invert_y),
                TargetEnv = ToStringOpt(ShaderCompilerOption_target_env),
                ShaderStage = ToStringOpt(ShaderCompilerOption_shader_stage),
                TargetSpv = ToStringOpt(ShaderCompilerOption_target_spv),
                GeneratedDebug = ToBool(ShaderCompilerOption_generate_debug),
                Hlsl16BitTypes = ToBool(ShaderCompilerOption_hlsl_16bit_types),
                HlslOffsets = ToBool(ShaderCompilerOption_hlsl_offsets),
                HlslFunctionality1 = ToBool(ShaderCompilerOption_hlsl_functionality1),
                AutoMapLocations = ToBool(ShaderCompilerOption_auto_map_locations),
                AutoBindUniforms = ToBool(ShaderCompilerOption_auto_bind_uniforms),
                HlslIomap = ToBool(ShaderCompilerOption_hlsl_iomap),
                Defines = ToStringOpt(ShaderCompilerOption_defines),
                Compression = ToStringOpt(ShaderCompilerOption_compression),
            };

            if (ShaderCompilerGlobalOption_include_directory != null)
            {
                foreach (var includeDirectory in ShaderCompilerGlobalOption_include_directory)
                {
                    shaderGlobalOptions.IncludeDirectories.Add(includeDirectory.ItemSpec);
                }
            }

            // As we need to generate the proper output files, we need to parse the output kind and the compression
            if (!TryParseOutputKind(shaderGlobalOptions.OutputKind, null, out var baseOutputKind)
                || !TryParseCompression(shaderGlobalOptions.Compression, null, out var baseCompression)
                || !CheckOptions(shaderGlobalOptions, null))
            {
                return false;
            }
            
            var contentFiles = new List<ITaskItem>();

            ShaderOutputKind? tarOutput = null;

            var depsBuilder = new StringBuilder();
            var isOutdated = false;
            var sourceOfOutputs = new Dictionary<string, string>(Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

            for (var i = 0; i < InputShaderFiles!.Length; i++)
            {
                var inputItem = InputShaderFiles[i];
                var sourceShaderFile = inputItem.GetMetadata("FullPath");

                var relativeOutputPath = NormalizePath(inputItem.GetMetadata(ShaderCompilerConstants.ShaderCompile_RelativePath));

                if (sourceOfOutputs.TryGetValue(relativeOutputPath, out var otherSourceShaderFile))
                {
                    Log.LogError(string.Equals(sourceShaderFile, otherSourceShaderFile, StringComparison.OrdinalIgnoreCase)
                        ? $"The shader `{sourceShaderFile}` is included several times. Use `<ShaderCompile Update=\"...\">` to set the options of a shader that is included by default."
                        : $"The shaders `{otherSourceShaderFile}` and `{sourceShaderFile}` have the same output `{relativeOutputPath}`. Use the metadata `Link` to give them a different one.");
                    return false;
                }
                sourceOfOutputs.Add(relativeOutputPath, sourceShaderFile);

                var relativeDepsPath = $"{relativeOutputPath}.deps";
                var relativeSpvPath = $"{relativeOutputPath}.spv";
                var depsPath = Path.Combine(cacheDirectory, relativeDepsPath);
                var spvPath = Path.Combine(cacheDirectory, relativeSpvPath);

                var item = new TaskItem(Escape(spvPath));
                item.SetMetadata(ShaderCompilerConstants.ShaderCompile_PathDeps, Escape(depsPath));
                item.SetMetadata(ShaderCompilerConstants.ShaderCompile_SourceFile, Escape(sourceShaderFile));

                var shaderFile = new JsonShaderFile()
                {
                    InputFilePath = sourceShaderFile,
                    OutputSpvPath = relativeSpvPath,
                    OutputDepsPath = relativeDepsPath,

                    OutputKind = ToStringOpt(inputItem.GetMetadata(nameof(ShaderCompilerOption_output_kind))),

                    Description = ToStringOpt(inputItem.GetMetadata(nameof(ShaderCompilerConstants.ShaderCompilerOption_description))),
                    EntryPoint = ToStringOpt(inputItem.GetMetadata(nameof(ShaderCompilerOption_entry_point))),
                    SourceLanguage = ToStringOpt(inputItem.GetMetadata(nameof(ShaderCompilerOption_source_language))),
                    OptimizationLevel = ToStringOpt(inputItem.GetMetadata(nameof(ShaderCompilerOption_optimization_level))),
                    InvertY = ToBool(inputItem.GetMetadata(nameof(ShaderCompilerOption_invert_y))),
                    TargetEnv = ToStringOpt(inputItem.GetMetadata(nameof(ShaderCompilerOption_target_env))),
                    ShaderStage = ToStringOpt(inputItem.GetMetadata(nameof(ShaderCompilerOption_shader_stage))),
                    TargetSpv = ToStringOpt(inputItem.GetMetadata(nameof(ShaderCompilerOption_target_spv))),
                    GeneratedDebug = ToBool(inputItem.GetMetadata(nameof(ShaderCompilerOption_generate_debug))),
                    Hlsl16BitTypes = ToBool(inputItem.GetMetadata(nameof(ShaderCompilerOption_hlsl_16bit_types))),
                    HlslOffsets = ToBool(inputItem.GetMetadata(nameof(ShaderCompilerOption_hlsl_offsets))),
                    HlslFunctionality1 = ToBool(inputItem.GetMetadata(nameof(ShaderCompilerOption_hlsl_functionality1))),
                    AutoMapLocations = ToBool(inputItem.GetMetadata(nameof(ShaderCompilerOption_auto_map_locations))),
                    AutoBindUniforms = ToBool(inputItem.GetMetadata(nameof(ShaderCompilerOption_auto_bind_uniforms))),
                    HlslIomap = ToBool(inputItem.GetMetadata(nameof(ShaderCompilerOption_hlsl_iomap))),
                    Defines = ToStringOpt(inputItem.GetMetadata(nameof(ShaderCompilerOption_defines))),
                    Compression = ToStringOpt(inputItem.GetMetadata(nameof(ShaderCompilerOption_compression))),
                };

                if (!CheckOptions(shaderFile, sourceShaderFile))
                {
                    return false;
                }

                var outputKind = baseOutputKind;
                if (!string.IsNullOrEmpty(shaderFile.OutputKind) && !TryParseOutputKind(shaderFile.OutputKind, sourceShaderFile, out outputKind))
                {
                    return false;
                }

                var compression = baseCompression;
                if (shaderFile.Compression != null)
                {
                    if (!TryParseCompression(shaderFile.Compression, sourceShaderFile, out compression))
                    {
                        return false;
                    }

                    // The property of the project is for the shaders that can be compressed, but this shader asks for it
                    if (compression != ShaderCompression.None && outputKind != ShaderOutputKind.CSharp)
                    {
                        Log.LogError($"The shader `{sourceShaderFile}` cannot be compressed with the output kind `{shaderFile.OutputKind ?? shaderGlobalOptions.OutputKind}`. The option `{nameof(ShaderCompilerOption_compression)}` is only for the output kind `csharp`.");
                        return false;
                    }
                }

                isOutdated |= !File.Exists(spvPath) || !File.Exists(depsPath);

                if (outputKind == ShaderOutputKind.CSharp)
                {
                    var sourceGenerateText = inputItem.GetMetadata(ShaderCompilerConstants.ShaderCompile_SourceGenerator);
                    var isSourceGenerate = string.Equals(sourceGenerateText, "true", StringComparison.OrdinalIgnoreCase);

                    if (isSourceGenerate)
                    {
                        if (compression == ShaderCompression.Zstandard && !SupportsZstandard())
                        {
                            Log.LogError($"The compression `zstd` of the shaders requires .NET 11 or later, but the project targets `{TargetFrameworkMoniker}`. Set `{nameof(ShaderCompilerOption_compression)}` to `gzip`, which works with any target framework.");
                            return false;
                        }

                        shaderFile.OutputCsPath = NormalizePath(inputItem.GetMetadata(ShaderCompilerConstants.ShaderCompile_RelativePathCSharp));
                        isOutdated |= !File.Exists(Path.Combine(CacheCSharpDirectory!, shaderFile.OutputCsPath));
                    }
                }
                else if (outputKind == ShaderOutputKind.Content)
                {
                    var taskItem = new TaskItem(Escape(spvPath));
                    taskItem.SetMetadata("Link", Escape(relativeSpvPath));
                    taskItem.SetMetadata("CopyToOutputDirectory", "PreserveNewest");

                    contentFiles.Add(taskItem);
                }
                else
                {
                    if (tarOutput.HasValue && tarOutput.Value != outputKind)
                    {
                        Log.LogError($"Invalid output kind `{outputKind}` for `{shaderFile.InputFilePath}`. Only one output kind is allowed per batch file. Found `{tarOutput.Value}` and `{outputKind}`");
                        return false;
                    }

                    tarOutput = outputKind;
                }
                
                shaderGlobalOptions.InputFiles.Add(shaderFile);
                
                if (File.Exists(depsPath))
                {
                    ReadOnlySpan<string> deps = File.ReadAllLines(depsPath);
                    // The last line contains only the prefix, otherwise the file was not entirely written
                    isOutdated |= deps.Length < 2 || deps[deps.Length - 1] != ShaderCompilerConstants.DepsMissingFilePrefix.ToString();
                    if (deps.Length > 0)
                    {
                        deps = deps.Slice(1); // The first line in the deps file is the hash of the options
                        depsBuilder.Length = 0;
                        for (var index = 0; index < deps.Length; index++)
                        {
                            var dep = deps[index];
                            if (dep.Length > 0 && dep[0] == ShaderCompilerConstants.DepsMissingFilePrefix)
                            {
                                isOutdated |= File.Exists(dep.Substring(1));
                                continue;
                            }

                            if (depsBuilder.Length > 0)
                            {
                                depsBuilder.Append(';');
                            }
                            depsBuilder.Append(Escape(dep));
                        }

                        item.SetMetadata(ShaderCompilerConstants.ShaderCompile_IncludeDependencies, depsBuilder.ToString());
                    }
                    else
                    {
                        item.SetMetadata(ShaderCompilerConstants.ShaderCompile_IncludeDependencies, string.Empty);
                    }
                }
                else
                {
                    item.SetMetadata(ShaderCompilerConstants.ShaderCompile_IncludeDependencies, string.Empty);
                }

                outputTasks[i] = item;
            }

            if (tarOutput.HasValue)
            {
                var tarFileName = $"{(string.IsNullOrEmpty(ShaderCompilerGlobalOption_root_namespace) ? "" : $"{ShaderCompilerGlobalOption_root_namespace}.")}{ShaderCompilerGlobalOption_class_name}.{(tarOutput.Value == ShaderOutputKind.Tar ? "tar" : "tar.gz")}";
                var tarFilePath = Path.Combine(cacheDirectory, tarFileName);
                var taskItem = new TaskItem(Escape(tarFilePath));
                taskItem.SetMetadata("Link", Escape(tarFileName));
                taskItem.SetMetadata("CopyToOutputDirectory", "PreserveNewest");
                contentFiles.Add(taskItem);

                isOutdated |= !File.Exists(tarFilePath);
            }

            // Without the marker file, the target ShaderCompile is not up-to-date
            if (isOutdated && File.Exists(ShaderCompilerOutputMarkerFile))
            {
                File.Delete(ShaderCompilerOutputMarkerFile!);
            }

            shaderGlobalOptions.InputFiles.Sort((a, b) => string.Compare(a.InputFilePath, b.InputFilePath, System.StringComparison.Ordinal));
            
            var sourceGenOptions = new JsonSerializerOptions
            {
                TypeInfoResolver = JsonShaderGenerationContext.Default,
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            };

            var json = JsonSerializer.Serialize(shaderGlobalOptions, sourceGenOptions);

            string? previousJson = null;
            if (File.Exists(batchFile))
            {
                previousJson = File.ReadAllText(batchFile);
            }

            // Update the file only if it has changed (To allow the compiler task to not be triggered if the file has not changed)
            if (json != previousJson)
            {
                File.WriteAllText(batchFile, json);
            }

            OutputCompiledShaders = outputTasks;
            ContentFiles = contentFiles.ToArray();

            GenerateHlslToolsConfig();

            return true;
        }

        /// <summary>
        /// Generates the HLSL Tools config file
        ///
        /// Readme: https://github.com/tgjones/HlslTools?tab=readme-ov-file#custom-preprocessor-definitions-and-additional-include-directories
        /// 
        /// C#: https://github.com/tgjones/HlslTools/blob/3cb3e76a8a5a35daf6f8e6fa5c32da7facf7175a/src/ShaderTools.CodeAnalysis/Options/ConfigFile.cs#L9-L24
        /// </summary>
        private void GenerateHlslToolsConfig()
        {
            if (!ShaderCompilerGlobalOption_generate_hlsl_tools_config)
            {
                return;
            }

            var hlslToolsConfig = new JsonHlslToolsConfig
            {
                Root = true
            };

            if (ShaderCompilerGlobalOption_include_directory != null)
            {
                foreach (var includeDirectory in ShaderCompilerGlobalOption_include_directory)
                {
                    hlslToolsConfig.HlslAdditionalIncludeDirectories.Add(includeDirectory.ItemSpec);
                }
            }

            if (!string.IsNullOrEmpty(ShaderCompilerOption_defines))
            {
                var defines = ShaderCompilerOption_defines!.Split(new[] {';'}, StringSplitOptions.RemoveEmptyEntries);
                foreach (var define in defines)
                {
                    var index = define.IndexOf('=');
                    if (index > 0)
                    {
                        var key = define.Substring(0, index);
                        var value = define.Substring(index + 1);
                        hlslToolsConfig.HlslPreprocessorDefinitions[key] = value;
                    }
                    else
                    {
                        hlslToolsConfig.HlslPreprocessorDefinitions[define] = "1";
                    }
                }
            }

            if (ShaderCompilerGlobalOption_hlsl_tools_config_file_path != null)
            {
                var sourceGenOptions = new JsonSerializerOptions
                {
                    TypeInfoResolver = JsonSerializerContextForHlslToolsConfig.Default,
                    WriteIndented = true,
                    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
                };

                var json = JsonSerializer.Serialize(hlslToolsConfig, sourceGenOptions);

                if (File.Exists(ShaderCompilerGlobalOption_hlsl_tools_config_file_path))
                {
                    var previousJson = File.ReadAllText(ShaderCompilerGlobalOption_hlsl_tools_config_file_path);
                    // No need to update the file if it hasn't changed
                    if (json == previousJson)
                    {
                        return;
                    }
                }
                
                File.WriteAllText(ShaderCompilerGlobalOption_hlsl_tools_config_file_path, json);
            }
        }

        private static string? ToStringOpt(string? value) => string.IsNullOrEmpty(value) ? null : value;

        /// <summary>
        /// Escapes a path for an item or a metadata: MSBuild unescapes them (`%20`), and splits a list at each `;`.
        /// </summary>
        private static string Escape(string path) => path.Replace("%", "%25").Replace(";", "%3B").Replace("*", "%2A").Replace("?", "%3F");

        /// <summary>
        /// Metadata are not normalized by MSBuild, while a backslash is a valid character of a file name on Unix.
        /// </summary>
        private static string NormalizePath(string path) => Path.DirectorySeparatorChar == '/' ? path.Replace('\\', '/') : path;

        private static bool? ToBool(string? value)
        {
            if (value != null)
            {
                value = value.Trim();
                if (string.Equals("true", value, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (string.Equals("false", value, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return null;
        }

        private bool SupportsZstandard()
        {
            if (string.IsNullOrEmpty(TargetFrameworkMoniker))
            {
                return true;
            }

            var framework = new FrameworkName(TargetFrameworkMoniker);
            return framework.Identifier == ".NETCoreApp" && framework.Version.Major >= 11;
        }

        /// <summary>
        /// Checks the options that only the compiler uses, so that an invalid value is reported with the name of the option in MSBuild.
        /// </summary>
        private bool CheckOptions(JsonShaderFileOptions options, string? sourceShaderFile)
        {
            return Check(options.SourceLanguage, nameof(ShaderCompilerOption_source_language), "glsl, hlsl")
                   && Check(options.TargetEnv, nameof(ShaderCompilerOption_target_env), "opengl, opengl4.5, vulkan, vulkan1.0, vulkan1.1, vulkan1.2, vulkan1.3, vulkan1.4")
                   && Check(options.TargetSpv, nameof(ShaderCompilerOption_target_spv), "spv1.0, spv1.1, spv1.2, spv1.3, spv1.4, spv1.5, spv1.6")
                   && Check(options.ShaderStage, nameof(ShaderCompilerOption_shader_stage), "anyhit, callable, closesthit, compute, fragment, geometry, intersection, miss, raygen, tesscontrol, tesseval, vertex");

            bool Check(string? value, string option, string validValues)
            {
                if (value is null || Array.IndexOf(validValues.Split([", "], StringSplitOptions.None), value) >= 0)
                {
                    return true;
                }

                LogInvalidValue(value, option, validValues, sourceShaderFile);
                return false;
            }
        }

        private bool TryParseCompression(string? value, string? sourceShaderFile, out ShaderCompression compression)
        {
            compression = ShaderCompression.None;
            if (value is null || ShaderCompressionParser.TryParse(value, out compression))
            {
                return true;
            }

            LogInvalidValue(value, nameof(ShaderCompilerOption_compression), ShaderCompressionParser.ValidValues, sourceShaderFile);
            return false;
        }

        private bool TryParseOutputKind(string? outputKind, string? sourceShaderFile, out ShaderOutputKind shaderOutputKind)
        {
            switch (outputKind)
            {
                case "csharp":
                    shaderOutputKind = ShaderOutputKind.CSharp;
                    return true;
                case "tar":
                    shaderOutputKind = ShaderOutputKind.Tar;
                    return true;
                case "tar.gz":
                    shaderOutputKind = ShaderOutputKind.TarGz;
                    return true;
                case "content":
                    shaderOutputKind = ShaderOutputKind.Content;
                    return true;
            }

            LogInvalidValue(outputKind, nameof(ShaderCompilerOption_output_kind), "content, csharp, tar, tar.gz", sourceShaderFile);
            shaderOutputKind = ShaderOutputKind.CSharp;
            return false;
        }

        /// <summary>
        /// Logs the error of an option, for a shader if its metadata has the value, or otherwise for the project.
        /// </summary>
        private void LogInvalidValue(string? value, string option, string validValues, string? sourceShaderFile)
        {
            var message = $"Invalid value `{value}` of the option `{option}`. Valid values are: {validValues}.";
            if (sourceShaderFile is null)
            {
                Log.LogError(message);
            }
            else
            {
                Log.LogError(null, null, null, sourceShaderFile, 1, 1, 1, 1, message);
            }
        }
    }
}

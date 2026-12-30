// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using static XenoAtom.Interop.libshaderc;

namespace XenoAtom.ShaderCompiler;

/// <summary>
/// Internal class used to compile a single shader file.
/// </summary>
internal unsafe partial class ShaderCompilerContext : IDisposable
{
    // A new version of the compiler can generate another output for the same input
    private static readonly string CompilerVersion = typeof(ShaderCompilerContext).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;

    // A deps file that doesn't end with this line, new line included, was not entirely written
    private static readonly string DepsLastLine = ShaderCompilerConstants.DepsMissingFilePrefix.ToString();

    private readonly ShaderCompilerApp _app;
    private readonly HashSet<string> _includedFiles = new();
    private readonly HashSet<string> _missingIncludedFiles = new();
    private readonly List<string> _allIncludeDirectories = new();
    private readonly shaderc_compiler_t _compiler;
    private GCHandle _handle;
    private readonly MemoryStream _hashStream = new();
    private readonly XxHash128 _xxHash128 = new();

    static ShaderCompilerContext() => ShaderCompilerNativeLibrary.Register();

    public ShaderCompilerContext(ShaderCompilerApp app)
    {
        _app = app;
        _compiler = shaderc_compiler_initialize();
        _handle = GCHandle.Alloc(this);
    }

    public ShaderCompilerApp App => _app;

    public void Reset()
    {
        _allIncludeDirectories.Clear();
        _includedFiles.Clear();
        _missingIncludedFiles.Clear();
    }

    public void Dispose()
    {
        if (_handle.IsAllocated)
        {
            _handle.Free();
        }
        
        if (_compiler.Value.Handle != nint.Zero)
        {
            shaderc_compiler_release(_compiler);
        }
    }

    public bool Run(ShaderFile shaderFile, TextWriter output, TextWriter error, ShaderFileOptions baseOptions)
    {
        // We have always the search path of the current directory
        _allIncludeDirectories.Clear();
        _allIncludeDirectories.AddRange(_app.GetAllIncludeDirectories());
        _allIncludeDirectories.Add(_app.CurrentDirectory);

        // Merge the options from the file on top of the base options
        var mergedOptions = ShaderFileOptions.Merge(baseOptions, shaderFile);

        var outputKind = mergedOptions.OutputKind;

        var inputFileName = shaderFile.InputFilePath;
        var inputFilePath = Path.Combine(_app.CurrentDirectory, inputFileName);

        string? csFileToGenerate = null;
        if (outputKind == ShaderOutputKind.CSharp && shaderFile.OutputCSharpPath != null && _app.CacheCSharpDirectory != null)
        {
            csFileToGenerate = Path.Combine(_app.CacheCSharpDirectory!, shaderFile.OutputCSharpPath!);
        }

        var outputSpvPath = _app.OutputFile;
        if (outputSpvPath == null && shaderFile.OutputSpvPath != null)
        {
            outputSpvPath = _app.CacheDirectory != null ? Path.Combine(_app.CacheDirectory, shaderFile.OutputSpvPath) : shaderFile.OutputSpvPath;
        }

        string? outputDepsPath = null;
        if (_app.GenerateDepsFile && shaderFile.OutputDepsPath != null)
        {
            outputDepsPath = _app.CacheDirectory != null ? Path.Combine(_app.CacheDirectory, shaderFile.OutputDepsPath) : shaderFile.OutputDepsPath;
        }

        // The compression is only an input of the C# file: without this file, a change of the option must not compile the shader again
        var compression = csFileToGenerate != null ? mergedOptions.Compression ?? ShaderCompression.None : ShaderCompression.None;
        mergedOptions.Compression = compression;

        var hashOfOptions = Hash(mergedOptions, shaderFile, outputSpvPath, csFileToGenerate != null);
        if (IsUpToDate(inputFilePath, outputSpvPath, outputDepsPath, csFileToGenerate, hashOfOptions))
        {
            _app.AddCompressionOfCSharp(compression);
            AddProcessedFile(shaderFile, outputKind, outputSpvPath);
            return true;
        }

        string shaderText;
        try
        {
            shaderText = _app.FileReadAllText(inputFilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteLines(error, [$"{inputFilePath}(1): error: {ex.Message}"]);
            return false;
        }

        var rcOptions = shaderc_compile_options_initialize();
        try
        {
            // Add macro definitions
            foreach (var define in mergedOptions.Defines)
            {
                shaderc_compile_options_add_macro_definition(rcOptions, define.Key, define.Value ?? string.Empty);
            }

            shaderc_compile_options_set_optimization_level(rcOptions, mergedOptions.OptimizationLevel ?? shaderc_optimization_level.shaderc_optimization_level_performance);

            delegate* unmanaged[Cdecl]<void*, byte*, int, byte*, nuint, shaderc_include_result*> includeCallback = &IncludeCallback;
            delegate* unmanaged[Cdecl]<void*, shaderc_include_result*, void> includeResultReleaser = &IncludeResultReleaser;
            shaderc_compile_options_set_include_callbacks(rcOptions, includeCallback, includeResultReleaser, (void*)GCHandle.ToIntPtr(_handle));

            var isHlslFileName = inputFileName.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase);
            var sourceLanguage = mergedOptions.SourceLanguage ?? (isHlslFileName ? shaderc_source_language.shaderc_source_language_hlsl : shaderc_source_language.shaderc_source_language_glsl);
            shaderc_compile_options_set_source_language(rcOptions, sourceLanguage);
            bool isHlsl = sourceLanguage == shaderc_source_language.shaderc_source_language_hlsl;

            if (mergedOptions.InvertY.HasValue)
            {
                shaderc_compile_options_set_invert_y(rcOptions, mergedOptions.InvertY.Value);
            }

            if (mergedOptions.TargetEnv.HasValue)
            {
                uint version = 0;
                shaderc_target_env targetEnv = shaderc_target_env.shaderc_target_env_default;
                switch (mergedOptions.TargetEnv.Value)
                {
                    case shaderc_env_version.shaderc_env_version_vulkan_1_0:
                    case shaderc_env_version.shaderc_env_version_vulkan_1_1:
                    case shaderc_env_version.shaderc_env_version_vulkan_1_2:
                    case shaderc_env_version.shaderc_env_version_vulkan_1_3:
                    case shaderc_env_version.shaderc_env_version_vulkan_1_4:
                        version = (uint)mergedOptions.TargetEnv.Value;
                        targetEnv = shaderc_target_env.shaderc_target_env_vulkan;
                        break;
                    case shaderc_env_version.shaderc_env_version_opengl_4_5:
                        version = (uint)mergedOptions.TargetEnv.Value;
                        targetEnv = shaderc_target_env.shaderc_target_env_opengl;
                        break;
                }

                shaderc_compile_options_set_target_env(rcOptions, targetEnv, version);
            }

            if (mergedOptions.TargetSpv.HasValue)
            {
                shaderc_compile_options_set_target_spirv(rcOptions, mergedOptions.TargetSpv.Value);
            }

            if (mergedOptions.GeneratedDebug.HasValue)
            {
                if (mergedOptions.GeneratedDebug.Value)
                {
                    shaderc_compile_options_set_generate_debug_info(rcOptions);
                }
            }

            if (isHlsl)
            {
                if (mergedOptions.HlslOffsets.HasValue)
                {
                    shaderc_compile_options_set_hlsl_offsets(rcOptions, mergedOptions.HlslOffsets.Value);
                }

                if (mergedOptions.HlslFunctionality1.HasValue)
                {
                    shaderc_compile_options_set_hlsl_functionality1(rcOptions, mergedOptions.HlslFunctionality1.Value);
                }

                if (mergedOptions.HlslIomap.HasValue)
                {
                    shaderc_compile_options_set_hlsl_io_mapping(rcOptions, mergedOptions.HlslIomap.Value);
                }

                if (mergedOptions.Hlsl16BitTypes.HasValue)
                {
                    shaderc_compile_options_set_hlsl_16bit_types(rcOptions, mergedOptions.Hlsl16BitTypes.Value);
                }
            }

            if (mergedOptions.AutoMapLocations.HasValue)
            {
                shaderc_compile_options_set_auto_map_locations(rcOptions, mergedOptions.AutoMapLocations.Value);
            }

            if (mergedOptions.AutoBindUniforms.HasValue)
            {
                shaderc_compile_options_set_auto_bind_uniforms(rcOptions, mergedOptions.AutoBindUniforms.Value);
            }

            var hasShaderSelectionFromFileName = false;
            shaderc_shader_kind shaderKind;

            if (mergedOptions.ShaderStage.HasValue)
            {
                shaderKind = mergedOptions.ShaderStage.Value;
            }
            else
            {
                hasShaderSelectionFromFileName = TryGetShaderKindFromFileName(isHlslFileName ? inputFileName.AsSpan(0, inputFileName.Length - ".hlsl".Length) : inputFileName, out shaderKind);
            }

            shaderc_compilation_result_t result;

            string? defaultOutputExtension = ".spv";

            // Clear the list of included files
            _includedFiles.Clear();
            _missingIncludedFiles.Clear();

            var entryPoint = mergedOptions.EntryPoint ?? "main";
            switch (mergedOptions.CompilerMode ?? ShaderCompilerMode.Default)
            {
                case ShaderCompilerMode.Default:
                case ShaderCompilerMode.PreprocessorAndCompile:
                    result = shaderc_compile_into_spv(_compiler, shaderText, shaderKind, inputFileName, entryPoint, rcOptions);
                    break;
                case ShaderCompilerMode.PreprocessorOnly:
                    defaultOutputExtension = null; // Only console output
                    result = shaderc_compile_into_preprocessed_text(_compiler, shaderText, shaderKind, inputFileName, entryPoint, rcOptions);
                    break;
                case ShaderCompilerMode.PreprocessorCompileAndDisassemble:
                    defaultOutputExtension = ".spvasm";
                    result = shaderc_compile_into_spv_assembly(_compiler, shaderText, shaderKind, inputFileName, entryPoint, rcOptions);
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }

            try
            {
                var status = shaderc_result_get_compilation_status(result);
                if (status != shaderc_compilation_status_success)
                {
                    WriteLines(error, GetErrorLines(result, status, inputFilePath));
                    return false;
                }

                var span = new ReadOnlySpan<byte>(shaderc_result_get_bytes(result), checked((int)shaderc_result_get_length(result)));

                if (defaultOutputExtension == null)
                {
                    _app.NotifyOnlyPreprocessedFile();
                    var text = Encoding.UTF8.GetString(span);
                    lock (output)
                    {
                        output.Write(text);
                    }
                }
                else
                {
                    if (shaderc_result_get_num_warnings(result) > 0)
                    {
                        WriteLines(error, ParseLines(shaderc_result_get_error_message(result) ?? string.Empty));
                        if (_app.WarningsAsErrors)
                        {
                            return false;
                        }
                    }

                    string outputFile;
                    if (outputSpvPath != null)
                    {
                        outputFile = outputSpvPath;
                    }
                    else if (hasShaderSelectionFromFileName)
                    {
                        outputFile = $"{inputFileName}{defaultOutputExtension}";
                    }
                    else
                    {
                        outputFile = Path.ChangeExtension(inputFileName, defaultOutputExtension);
                    }

                    try
                    {
                        WriteOutputs(shaderFile, span, outputFile, outputDepsPath, csFileToGenerate, compression, hashOfOptions);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        WriteLines(error, [$"{inputFilePath}(1): error: Cannot write the output. {ex.Message}"]);
                        return false;
                    }

                    _app.AddCompressionOfCSharp(compression);
                    AddProcessedFile(shaderFile, outputKind, outputSpvPath);
                }
            }
            finally
            {
                shaderc_result_release(result);
            }
        }
        finally
        {
            shaderc_compile_options_release(rcOptions);
        }

        return true;
    }

    /// <summary>
    /// Checks if the outputs of a previous run can be reused.
    /// </summary>
    private bool IsUpToDate(string inputFilePath, string? outputSpvPath, string? outputDepsPath, string? csFileToGenerate, Guid hashOfOptions)
    {
        if (!_app.Incremental ||
            outputDepsPath is null ||
            outputSpvPath is null ||
            !_app.FileExists(inputFilePath) ||
            !_app.FileExists(outputSpvPath) ||
            !_app.FileExists(outputDepsPath) ||
            (csFileToGenerate != null && !_app.FileExists(csFileToGenerate)))
        {
            return false;
        }

        // First entry in the deps file is the hash, the following entries are the include files, and the files that would be included instead if they existed
        var depsContent = _app.FileReadAllText(outputDepsPath);
        var depsLines = depsContent.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries);
        if (depsLines.Length < 2 || !depsContent.EndsWith('\n') || depsLines[^1] != DepsLastLine || !Guid.TryParse(depsLines[0], out var guid) || guid != hashOfOptions)
        {
            return false;
        }

        var outputLastWriteTime = _app.GetCachedLastWriteTimeUtc(outputSpvPath);
        if (csFileToGenerate != null)
        {
            var csLastWriteTime = _app.GetCachedLastWriteTimeUtc(csFileToGenerate);
            if (csLastWriteTime < outputLastWriteTime)
            {
                outputLastWriteTime = csLastWriteTime;
            }
        }

        if (_app.GetCachedLastWriteTimeUtc(inputFilePath) > outputLastWriteTime)
        {
            return false;
        }

        foreach (var includedFile in depsLines.AsSpan(1..^1))
        {
            if (includedFile.StartsWith(ShaderCompilerConstants.DepsMissingFilePrefix))
            {
                if (_app.FileExists(includedFile[1..]))
                {
                    return false;
                }
                continue;
            }

            // An include file that was deleted might be found in another directory
            if (!_app.FileExists(includedFile) || _app.GetCachedLastWriteTimeUtc(includedFile) > outputLastWriteTime)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Notifies that the SPIR-V of a shader is available (for tar/tar.gz postprocessing).
    /// </summary>
    private void AddProcessedFile(ShaderFile shaderFile, ShaderOutputKind? outputKind, string? outputSpvPath)
    {
        if (outputKind.HasValue && outputSpvPath != null && shaderFile.OutputSpvPath != null)
        {
            _app.AddProcessedFile(shaderFile.OutputSpvPath, outputSpvPath, outputKind.Value);
        }
    }

    private void WriteOutputs(ShaderFile shaderFile, ReadOnlySpan<byte> spv, string outputFile, string? outputDepsPath, string? csFileToGenerate, ShaderCompression compression, Guid hashOfOptions)
    {
        CreateDirectoryOfFile(outputFile);

        string? depsFile = null;
        if (_app.GenerateDepsFile)
        {
            depsFile = string.IsNullOrEmpty(outputDepsPath) ? Path.ChangeExtension(outputFile, ".deps") : outputDepsPath;
            CreateDirectoryOfFile(depsFile);

            // The deps file states that the other outputs are up-to-date: it must not exist while they are written, in case the compiler is stopped
            if (_app.FileExists(depsFile))
            {
                _app.FileDelete(depsFile);
            }
        }

        if (csFileToGenerate != null)
        {
            var csharpContent = ShaderCompilerHelper.GenerateCSharpFile(spv, shaderFile.OutputCSharpPath!, _app.RootNamespace ?? "", _app.ClassName ?? "CompiledShaders", shaderFile.Description, compression);
            CreateDirectoryOfFile(csFileToGenerate);
            _app.FileWriteAllBytes(csFileToGenerate, Encoding.UTF8.GetBytes(csharpContent));
        }

        _app.FileWriteAllBytes(outputFile, spv.ToArray());

        if (depsFile != null)
        {
            var depsContentBuilder = new StringBuilder();
            depsContentBuilder.Append(hashOfOptions).AppendLine();
            foreach (var includedFile in _includedFiles.Order(StringComparer.Ordinal))
            {
                depsContentBuilder.AppendLine(includedFile);
            }
            foreach (var missingFile in _missingIncludedFiles.Order(StringComparer.Ordinal))
            {
                depsContentBuilder.Append(ShaderCompilerConstants.DepsMissingFilePrefix).AppendLine(missingFile);
            }
            depsContentBuilder.AppendLine(DepsLastLine);

            _app.FileWriteAllBytes(depsFile, Encoding.UTF8.GetBytes(depsContentBuilder.ToString()));
        }
    }

    private static void CreateDirectoryOfFile(string file)
    {
        var directory = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    /// <summary>
    /// Calculates a hash of everything, apart from the content of the files, that has an influence on the outputs of a shader.
    /// </summary>
    private Guid Hash(ShaderFileOptions mergedOptions, ShaderFile shaderFile, string? outputSpvPath, bool generateCSharp)
    {
        var hashOfOptions = mergedOptions.Hash(_xxHash128, _hashStream);

        _xxHash128.Reset();
        _xxHash128.Append(MemoryMarshal.AsBytes(new ReadOnlySpan<Guid>(in hashOfOptions)));
        AppendToHash(CompilerVersion);
        // The outputs of a shader with warnings are not valid anymore when its warnings become errors
        AppendToHash(_app.WarningsAsErrors ? "warnings-as-errors" : null);
        // Another file, even an older one, can take the place of the input for the same output
        AppendToHash(Path.Combine(_app.CurrentDirectory, shaderFile.InputFilePath));
        // The deps file is the same with and without an explicit output file
        AppendToHash(outputSpvPath);
        foreach (var includeDirectory in _allIncludeDirectories)
        {
            AppendToHash(includeDirectory);
        }

        if (generateCSharp)
        {
            AppendToHash(shaderFile.OutputCSharpPath);
            AppendToHash(shaderFile.Description);
            AppendToHash(_app.RootNamespace);
            AppendToHash(_app.ClassName);
        }

        return Unsafe.BitCast<UInt128, Guid>(_xxHash128.GetCurrentHashAsUInt128());
    }

    private void AppendToHash(string? value)
    {
        var length = value?.Length ?? -1;
        _xxHash128.Append(MemoryMarshal.AsBytes(new ReadOnlySpan<int>(in length)));
        _xxHash128.Append(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    private static bool TryGetShaderKindFromFileName(ReadOnlySpan<char> fileName, out shaderc_shader_kind shaderKind)
    {
        ReadOnlySpan<(string Extension, shaderc_shader_kind Kind)> extensions =
        [
            (".vert", shaderc_shader_kind.shaderc_vertex_shader),
            (".frag", shaderc_shader_kind.shaderc_fragment_shader),
            (".comp", shaderc_shader_kind.shaderc_compute_shader),
            (".geom", shaderc_shader_kind.shaderc_geometry_shader),
            (".tesc", shaderc_shader_kind.shaderc_tess_control_shader),
            (".tese", shaderc_shader_kind.shaderc_tess_evaluation_shader),
        ];

        foreach (var (extension, kind) in extensions)
        {
            if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                shaderKind = kind;
                return true;
            }
        }

        shaderKind = shaderc_shader_kind.shaderc_glsl_infer_from_source;
        return false;
    }

    private static string[] GetErrorLines(shaderc_compilation_result_t result, shaderc_compilation_status status, string inputFilePath)
    {
        if (status == shaderc_compilation_status_invalid_stage)
        {
            return [$"{Path.GetFullPath(inputFilePath)}(1,1): error: Stage not specified by #pragma or not inferred from file extension"];
        }

        var errorMessage = shaderc_result_get_error_message(result);
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return [$"{Path.GetFullPath(inputFilePath)}(1): error: {status}"];
        }

        var lines = ParseLines(errorMessage);
        if (!Array.Exists(lines, line => line.Contains("): error: ", StringComparison.Ordinal)))
        {
            // Some errors (e.g. `shaderc: internal error: ...`), which can follow warnings, don't tell the file
            var index = Math.Max(0, Array.FindIndex(lines, line => !line.Contains("): warning: ", StringComparison.Ordinal)));
            lines[index] = $"{Path.GetFullPath(inputFilePath)}(1): error: {lines[index]}";
        }
        return lines;
    }

    private static void WriteLines(TextWriter error, string[] lines)
    {
        lock (error)
        {
            foreach (var line in lines)
            {
                error.WriteLine(line);
            }
        }
    }

    [GeneratedRegex(@"(?<path>.*?)(:(?<line>\d+))?: (?<kind>error|warning): (?<message>.*)")]
    private static partial Regex RegexMatchLine();

    /// <summary>
    /// Converts the messages of shaderc to the format `path(line): error: message` known by MSBuild and the IDEs.
    /// </summary>
    private static string[] ParseLines(string text)
    {
        var lines = text.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries);

        var regex = RegexMatchLine();
        for (var i = 0; i < lines.Length; i++)
        {
            var match = regex.Match(lines[i]);
            if (match.Success)
            {
                var line = match.Groups["line"];
                lines[i] = $"{match.Groups["path"].Value}({(line.Success ? line.Value : "1")}): {match.Groups["kind"].Value}: {match.Groups["message"].Value}";
            }
        }

        return lines;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static shaderc_include_result* IncludeCallback(void* user_data, byte* requested_source, int typeI, byte* requesting_source, nuint include_depth)
    {
        var context = (ShaderCompilerContext)GCHandle.FromIntPtr((nint)user_data).Target!;
        var app = context.App;

        var requestedSource = Marshal.PtrToStringUTF8((nint)requested_source)!;
        var requestingSource = Marshal.PtrToStringUTF8((nint)requesting_source)!;

        var type = (shaderc_include_type)typeI;

        var includeResult = (shaderc_include_result*)NativeMemory.AllocZeroed((nuint)sizeof(shaderc_include_result));
        try
        {
            if (type == shaderc_include_type.shaderc_include_type_relative)
            {
                var includeDirectory = Path.Combine(app.CurrentDirectory, Path.GetDirectoryName(requestingSource) ?? string.Empty);
                {
                    var includeFile = Path.GetFullPath(Path.Combine(includeDirectory, requestedSource));
                    if (app.FileExists(includeFile))
                    {
                        var content = app.FileReadAllText(includeFile);
                        includeResult->content = AllocateString(content, out includeResult->content_length);
                        includeResult->source_name = AllocateString(includeFile, out includeResult->source_name_length);
                        context._includedFiles.Add(includeFile);
                        goto include_found;
                    }
                    context._missingIncludedFiles.Add(includeFile);
                }
            }

            foreach (var includeDirectory in context._allIncludeDirectories)
            {
                // Make sure that we support relative include directories
                var fullIncludeDirectory = Path.Combine(app.CurrentDirectory, includeDirectory);
                var includeFile = Path.GetFullPath(Path.Combine(fullIncludeDirectory, requestedSource));
                if (app.FileExists(includeFile))
                {
                    var content = app.FileReadAllText(includeFile);
                    includeResult->content = AllocateString(content, out includeResult->content_length);
                    includeResult->source_name = AllocateString(includeFile, out includeResult->source_name_length);
                    context._includedFiles.Add(includeFile);
                    break;
                }
                context._missingIncludedFiles.Add(includeFile);
            }

            include_found:
            if (includeResult->content == null)
            {
                SetIncludeError(includeResult, $"Cannot find the include file `{requestedSource}`");
            }
        }
        catch (Exception ex)
        {
            // An exception cannot go through the native code
            SetIncludeError(includeResult, $"Cannot read the include file `{requestedSource}`: {ex.Message}");
        }

        return includeResult;
    }

    private static void SetIncludeError(shaderc_include_result* includeResult, string message)
    {
        // shaderc expects the message in the content, and an empty name for the source
        includeResult->content = AllocateString(message, out includeResult->content_length);
        includeResult->source_name_length = 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void IncludeResultReleaser(void* userData, shaderc_include_result* includeResult)
    {
        if (includeResult == null) return;

        if (includeResult->content != null)
        {
            NativeMemory.Free((void*)includeResult->content);
        }

        if (includeResult->source_name != null)
        {
            NativeMemory.Free((void*)includeResult->source_name);
        }

        NativeMemory.Free((void*)includeResult);
    }

    private static byte* AllocateString(string content, out nuint length)
    {
        length = (nuint)Encoding.UTF8.GetByteCount(content);
        var byteContent = (byte*)NativeMemory.Alloc((nuint)length + 1);
        fixed (char* pContent = content)
        {
            Encoding.UTF8.GetBytes(pContent, content.Length, byteContent, (int)length);
        }
        byteContent[length] = 0;
        return byteContent;
    }
}
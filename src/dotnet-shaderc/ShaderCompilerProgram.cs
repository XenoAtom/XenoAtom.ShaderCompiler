// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;
using XenoAtom.CommandLine;
using static XenoAtom.Interop.libshaderc;

namespace XenoAtom.ShaderCompiler;

/// <summary>
/// Command-line program for the ShaderCompilerApp.
/// </summary>
public class ShaderCompilerProgram
{
    /// <summary>
    /// Entry point for the ShaderCompilerProgram.
    /// </summary>
    public static async Task<int> Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable(ShaderCompilerConstants.Utf8OutputEnvironmentVariable) == "1")
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }

        var app = CreateCommandApp();
        return await app.RunAsync(args);
    }

    /// <summary>
    /// Creates a new instance of <see cref="CommandApp"/> for the ShaderCompilerApp.
    /// </summary>
    /// <param name="config">The configuration for the command line app.</param>
    public static CommandApp CreateCommandApp(CommandConfig? config = null)
    {
        const string _ = "";
        var app = new ShaderCompilerApp()
        {
            GetCommandException = message => new CommandException(message),
            GetOptionException = (message, paramName) => new CommandOptionException(message, paramName)
        };
        var inputFileNames = new List<string>();
        var commandApp = new CommandApp("dotnet-shaderc", config: config)
        {
            _,
            "A command-line GLSL/HLSL to SPIR-V compiler with Clang-compatible arguments.",
            _,
            "Overall Options:",
            _,
            new HelpOption(),
            new VersionOption(),
            {"o=", "The SPIR-V {<output_file>}, expecting a single input file.", v => app.OutputFile = v},
            {"batch=", "A batch {<file>} containing a JSON representation of the items to compile.", v => app.BatchFile = v},
            {"generate-deps", "Generates deps file used by build system.", v => app.GenerateDepsFile = v != null },
            {"max-thread-count=", $"The maximum {{<number>}} of threads to use to compile all the inputs. Default is 0 (Maximum number of cores available)", (int threadCount) =>
                {
                    app.MaxThreadCount = threadCount;
                }
            },
            _,
            "Language and Mode Selection Options:",
            _,
            {"invert-y", "Invert the Y axis of the coordinate system.", v => app.InvertY = v != null},
            {"shader-stage=", $"lets you specify the shader {{<stage>}} for one or more inputs from the command line. Possible values are: {string.Join(", ", ArgumentParser.ShaderKindValues)}.", v => app.ShaderStage = ArgumentParser.ParseShaderStage(v!, message => new CommandOptionException(message, "shader-stage"))},
            {"target-env=", $"The target environment {{<value>}} for the shader. Possible values are: {string.Join(", ", ArgumentParser.TargetEnvValues)}.", v => app.TargetEnv = ArgumentParser.ParseTargetEnv(v!, message => new CommandOptionException(message, "target-env"))},
            {"target-spv=", $"Specify the SPIR-V {{<version>}} to be used by the generated module. Possible values are: {string.Join(", ", ArgumentParser.TargetSpvValues)}.", v => app.TargetSpv = ArgumentParser.ParseTargetSpv(v!, message => new CommandOptionException(message, "target-spv"))},
            {"x=", $"specify the {{<lang>}} of the input shader files. Possible values are: {string.Join(", ", ArgumentParser.SourceLanguageValues)}.", v => app.SourceLanguage = ArgumentParser.ParseSourceLanguage(v!, message => new CommandOptionException(message, "x"))},
            _,
            "Compilation Stage Selection Options:",
            {"c", "Run the preprocessing and compiling stage.", v =>
            {
                if (v != null) app.CompilerMode = ShaderCompilerMode.PreprocessorAndCompile;
            }},
            {"E", "Run the preprocessing stage.", v =>
            {
                if (v != null) app.CompilerMode = ShaderCompilerMode.PreprocessorOnly;
            }},
            {"S", "Run the preprocessing, compiling, and then disassembling stage.", v =>
            {
                if (v != null) app.CompilerMode = ShaderCompilerMode.PreprocessorCompileAndDisassemble;
            }},
            _,
            "Preprocessor Options:",
            { "D:|define:", "Add a macro {0:name} and an optional {1:value}", (k, v) =>
                {
                    if (k is null) throw new CommandOptionException("Expecting a macro name", "D");
                    app.Defines.Add(new(k, v));
                }
            },
            { "I=|include-dir=", "Adds the specified {<directory>} to the search path for include files.", app.IncludeDirectories },
            _,
            "Code Generation Options:",
            _,
            {"g", "Generate debug information.", v => app.GeneratedDebug = v != null},
            {"O:", "-O0 No optimization. This level generates the most debuggable code. -Os Enables optimizations to reduce code size. -O The default optimization level for better performance.", v =>
                {
                    app.OptimizationLevel = v switch
                    {
                        null or "" => shaderc_optimization_level.shaderc_optimization_level_performance,
                        "0" => shaderc_optimization_level.shaderc_optimization_level_zero,
                        "s" => shaderc_optimization_level.shaderc_optimization_level_size,
                        _ => throw new CommandOptionException($"Invalid optimization level: {v}. Valid values are: -O, -O0, -Os", "O")
                    };
                }
            },
            {"hlsl-16bit-types", "Enables 16bit types for HLSL compilation.", v => app.Hlsl16BitTypes = v != null},
            {"hlsl-offsets", "Use HLSL packing rules instead of GLSL rules when determining offsets of members of blocks. This option is always on when compiling for HLSL.", v => app.HlslOffsets = v != null},
            {"hlsl-functionality1", "Enable extension SPV_GOOGLE_hlsl_functionality1.", v => app.HlslFunctionality1 = v != null},
            {"entry-point=", "The entry point function {<name>}.", v => app.EntryPoint = v!},
            {"auto-map-locations", "Automatically assign locations to all shader inputs and outputs. For HLSL compilation, this option is on by default.", v => app.AutoMapLocations = v != null},
            {"auto-bind-uniforms", "Directs the compiler to automatically assign binding numbers to uniform variables, when an explicit binding is not specified in the shader source.", v => app.AutoBindUniforms = v != null},
            {"compression:", "Compress the shaders that a batch file embeds in C#. The {<method>} can be zstd, which is the default, gzip or false. The options of the batch file take precedence.", v =>
                {
                    app.Compression = ShaderCompressionParser.TryParse(string.IsNullOrEmpty(v) ? "true" : v, out var compression)
                        ? compression
                        : throw new CommandOptionException($"Invalid compression: {v}. Valid values are: zstd, gzip, false", "compression");
                }
            },
            _,
            "Arguments:",
            _,
            { "<input_file>*", "The GLSL/HLSL input files to compile. At least one is required without --batch.", inputFileNames },
            new ResponseFileSource(),
            // Run the command
            (CommandRunContext context, string[] _) =>
            {
                if (app.BatchFile is null && app.Compression is not (null or ShaderCompression.None))
                {
                    throw new CommandOptionException("The compression is only for shaders embedded in C#, which requires a batch file (--batch)", "compression");
                }

                app.InputFiles.AddRange(inputFileNames.Select(x => new ShaderFile(x)
                {
                    OutputSpvPath = app.OutputFile
                }));

                return ValueTask.FromResult(app.Run(context.Out, context.Error));
            }
        };

        return commandApp;
    }
}
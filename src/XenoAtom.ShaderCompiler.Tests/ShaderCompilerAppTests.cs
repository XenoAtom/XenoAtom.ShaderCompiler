// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;

namespace XenoAtom.ShaderCompiler.Tests;

/// <summary>
/// Tests of <see cref="ShaderCompilerApp"/> used as a library, without MSBuild.
/// </summary>
[TestClass]
public class ShaderCompilerAppTests
{
    private const string VertexShader = """
        float4 main(float4 position : POSITION) : SV_POSITION
        {
            return position;
        }
        """;

    private const string TwoEntryPoints = """
        float4 VSMain(float4 position : POSITION) : SV_POSITION
        {
            return position;
        }

        float4 main(float4 position : POSITION) : SV_POSITION
        {
            return position * 2.0;
        }
        """;

    private const string InvalidShader = """
        float4 main(float4 position : POSITION) : SV_POSITION
        {
            return position + @;
        }
        """;

    private const string ShaderWithWarning = """
        #version 450
        #extension GL_NOT_THERE : warn
        void main() { gl_Position = vec4(1.0); }
        """;

    private string _folder = string.Empty;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public void Initialize()
    {
        // The rows of a test run in parallel
        _folder = Path.Combine(AppContext.BaseDirectory, "ShaderCompilerAppTests", $"{TestContext.TestName}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_folder);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_folder, true);

    [TestMethod]
    public void EntryPointOfFileIsUsed()
    {
        Write("Test.vert.hlsl", TwoEntryPoints);
        var options = CreateBatch("Test.vert.hlsl");
        options.InputFiles[0].EntryPoint = "VSMain";

        AssertSuccess(Run(options));

        Assert.AreEqual("VSMain", GetEntryPoint(ReadSpv("Test.vert.hlsl")));
    }

    [TestMethod]
    public void EntryPointOfBatchIsUsed()
    {
        Write("Test.vert.hlsl", TwoEntryPoints);
        var options = CreateBatch("Test.vert.hlsl");
        options.EntryPoint = "VSMain";

        AssertSuccess(Run(options));

        Assert.AreEqual("VSMain", GetEntryPoint(ReadSpv("Test.vert.hlsl")));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(4)]
    public void MissingInputIsReportedAsError(int maxThreadCount)
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Missing.vert.hlsl", "Test.vert.hlsl");
        options.MaxThreadCount = maxThreadCount.ToString();

        var result = Run(options);

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains($"{Path.Combine(_folder, "Missing.vert.hlsl")}(1): error: ", result.Output);
        // The other shader is still compiled
        ReadSpv("Test.vert.hlsl");
    }

    [TestMethod]
    public void MissingStageIsReportedWithFullPath()
    {
        Write("Test.hlsl", VertexShader);

        var result = Run(CreateBatch("Test.hlsl"));

        Assert.AreEqual(1, result.ExitCode);
        Assert.StartsWith($"{Path.Combine(_folder, "Test.hlsl")}(1,1): error: Stage not specified", result.Output);
    }

    [TestMethod]
    public void WarningsAreReportedOnlyWhenCompiling()
    {
        Write("Test.vert", ShaderWithWarning);
        Write("Test2.vert", "#version 450\n#include \"extension.h\"\nvoid main() { gl_Position = vec4(1.0); }\n");
        Write("extension.h", "\n\n#extension GL_NOT_THERE : warn\n");
        var options = CreateBatch("Test.vert", "Test2.vert");

        var result = Run(options);

        AssertSuccess(result);
        var lines = result.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        CollectionAssert.AreEquivalent(new[]
        {
            $"{Path.Combine(_folder, "Test.vert")}(2): warning: '#extension' : extension not supported: GL_NOT_THERE",
            $"{Path.Combine(_folder, "extension.h")}(3): warning: '#extension' : extension not supported: GL_NOT_THERE",
        }, lines);
        Assert.IsNotEmpty(ReadSpv("Test.vert"));

        result = Run(options);
        AssertSuccess(result);
        Assert.AreEqual(string.Empty, result.Output);
    }

    [TestMethod]
    public void WarningsAsErrorsFailsUntilFixed()
    {
        Write("Test.vert", ShaderWithWarning);
        var options = CreateBatch("Test.vert");
        AssertSuccess(Run(options));

        // The shader is up-to-date, but its warnings are now errors
        options.WarningsAsErrors = true;
        for (var i = 0; i < 2; i++)
        {
            var result = Run(options);
            Assert.AreEqual(1, result.ExitCode);
            Assert.Contains("Test.vert(2): warning: ", result.Output);
            Assert.IsEmpty(result.WrittenFiles);
        }

        Write("Test.vert", "#version 450\nvoid main() { gl_Position = vec4(1.0); }\n");
        AssertSuccess(Run(options));
    }

    [TestMethod]
    public void InternalErrorIsReportedWithFile()
    {
        Write("Test.vert", ShaderWithWarning);
        var options = CreateBatch("Test.vert");
        options.TargetEnv = "vulkan1.0";
        options.TargetSpv = "spv1.6";

        var result = Run(options);

        Assert.AreEqual(1, result.ExitCode);
        var lines = result.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(2, lines, result.Output);
        Assert.StartsWith($"{Path.Combine(_folder, "Test.vert")}(2): warning: ", lines[0]);
        Assert.StartsWith($"{Path.Combine(_folder, "Test.vert")}(1): error: shaderc: internal error: ", lines[1]);
    }

    [TestMethod]
    public void MissingIncludeIsReportedAsError()
    {
        Write("Test.vert.hlsl", $"\n#include \"not_there.hlsl\"\n{VertexShader}");

        var result = Run(CreateBatch("Test.vert.hlsl"));

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains($"{Path.Combine(_folder, "Test.vert.hlsl")}(2): error: ", result.Output);
        Assert.Contains("not_there.hlsl", result.Output);
    }

    [TestMethod]
    public void StageIsInferredFromExtensionInAnyCase()
    {
        Write("Test.VERT.HLSL", VertexShader);

        AssertSuccess(Run(CreateBatch("Test.VERT.HLSL")));
    }

    [TestMethod]
    public void DefineKeepsEqualSignsInValue()
    {
        Write("Test.vert.hlsl", """
            #if !(IS_EQUAL)
            #error The value of the define is truncated
            #endif
            float4 main(float4 position : POSITION) : SV_POSITION { return position; }
            """);
        var options = CreateBatch("Test.vert.hlsl");
        options.Defines = "IS_EQUAL=1==1";

        AssertSuccess(Run(options));
    }

    [TestMethod]
    [DataRow("vulkan1.0", 0x00010000u)]
    [DataRow("vulkan1.1", 0x00010300u)]
    [DataRow("vulkan1.2", 0x00010500u)]
    [DataRow("vulkan1.3", 0x00010600u)]
    [DataRow("vulkan1.4", 0x00010600u)]
    [DataRow("opengl4.5", 0x00010000u)]
    public void TargetEnvSelectsSpirvVersion(string targetEnv, uint expectedVersion)
    {
        Write("Test.vert", "#version 450\nvoid main() { gl_Position = vec4(1.0); }\n");
        var options = CreateBatch("Test.vert");
        options.TargetEnv = targetEnv;

        AssertSuccess(Run(options));

        Assert.AreEqual(expectedVersion, BinaryPrimitives.ReadUInt32LittleEndian(ReadSpv("Test.vert").AsSpan(4)));
    }

    [TestMethod]
    public void IncrementalDoesNothingWhenUpToDate()
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Test.vert.hlsl");
        AssertSuccess(Run(options));

        var result = Run(options);

        AssertSuccess(result);
        Assert.IsEmpty(result.WrittenFiles);
    }

    [TestMethod]
    [DataRow("namespace")]
    [DataRow("class")]
    [DataRow("description")]
    [DataRow("include")]
    [DataRow("define")]
    [DataRow("compression")]
    public void IncrementalRecompilesWhenOptionChanges(string option)
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Test.vert.hlsl");
        AssertSuccess(Run(options));

        switch (option)
        {
            case "namespace":
                options.RootNamespace = "NewNamespace";
                break;
            case "class":
                options.ClassName = "NewClass";
                break;
            case "description":
                options.InputFiles[0].Description = "New description";
                break;
            case "include":
                options.IncludeDirectories.Add("NewDirectory");
                break;
            case "define":
                options.Defines = "NEW_DEFINE";
                break;
            case "compression":
                options.Compression = "zstd";
                break;
        }

        var result = Run(options);

        AssertSuccess(result);
        Assert.Contains("Test.vert.hlsl.cs", result.WrittenFiles);
        Assert.IsEmpty(Run(options).WrittenFiles);
    }

    [TestMethod]
    [DataRow("spv/Test.vert.hlsl.spv")]
    [DataRow("spv/Test.vert.hlsl.deps")]
    [DataRow("cs/Test.vert.hlsl.cs")]
    public void IncrementalRecompilesWhenOutputIsMissing(string output)
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Test.vert.hlsl");
        AssertSuccess(Run(options));

        var outputFile = Path.Combine(_folder, output);
        File.Delete(outputFile);

        AssertSuccess(Run(options));
        Assert.IsTrue(File.Exists(outputFile), $"The file `{outputFile}` was not generated again");
    }

    [TestMethod]
    public void IncrementalRecompilesAfterFailureToWriteOutput()
    {
        Write("Test.vert.hlsl", TwoEntryPoints);
        var options = CreateBatch("Test.vert.hlsl");
        AssertSuccess(Run(options));

        // The options change, but the compiler stops before it writes the SPIR-V
        options.EntryPoint = "VSMain";
        var result = Run(options, app =>
        {
            var writeAllBytes = app.FileWriteAllBytes;
            app.FileWriteAllBytes = (path, content) =>
            {
                if (path.EndsWith(".spv")) throw new IOException("Disk full");
                writeAllBytes(path, content);
            };
        });
        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("Test.vert.hlsl(1): error: Cannot write the output. Disk full", result.Output);

        AssertSuccess(Run(options));
        Assert.AreEqual("VSMain", GetEntryPoint(ReadSpv("Test.vert.hlsl")));
    }

    [TestMethod]
    public void IncrementalRecompilesWhenIncludeIsHidden()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "include"));
        Write("include/factor.hlsl", "#define FACTOR 1.0\n");
        Write("Test.vert.hlsl", "#include \"factor.hlsl\"\nfloat4 main(float4 position : POSITION) : SV_POSITION { return position * FACTOR; }\n");
        var options = CreateBatch("Test.vert.hlsl");
        options.IncludeDirectories.Add("include");
        AssertSuccess(Run(options));
        Assert.IsEmpty(Run(options).WrittenFiles);

        // This file is found before the one in the include directory. It is older than the outputs.
        Write("factor.hlsl", "#error Found\n");
        File.SetLastWriteTimeUtc(Path.Combine(_folder, "factor.hlsl"), DateTime.UtcNow.AddDays(-1));

        Assert.AreEqual(1, Run(options).ExitCode);
    }

    [TestMethod]
    public void SameInstanceCanRunSeveralTimes()
    {
        foreach (var name in new[] { "a", "b" })
        {
            Directory.CreateDirectory(Path.Combine(_folder, name));
            Write($"{name}/factor.hlsl", $"#define FACTOR {(name == "a" ? 1 : 2)}.0\n");
        }
        Write("Test.vert.hlsl", "#include <factor.hlsl>\nfloat4 main(float4 position : POSITION) : SV_POSITION { return position + FACTOR; }\n");
        var options = CreateBatch("Test.vert.hlsl");
        options.IncludeDirectories.Add("a");
        var batchFile = WriteBatch(options);
        using var app = new ShaderCompilerApp { CurrentDirectory = _folder, BatchFile = batchFile };
        Assert.AreEqual(0, app.Run(TextWriter.Null));
        var spv = ReadSpv("Test.vert.hlsl");

        // The second run is up-to-date
        var writtenFiles = 0;
        var writeAllBytes = app.FileWriteAllBytes;
        app.FileWriteAllBytes = (path, content) =>
        {
            writtenFiles++;
            writeAllBytes(path, content);
        };
        Assert.AreEqual(0, app.Run(TextWriter.Null));
        Assert.AreEqual(0, writtenFiles);
        Assert.IsEmpty(app.IncludeDirectories);

        // The include directories of the previous batch are not used anymore
        options.IncludeDirectories[0] = "b";
        WriteBatch(options);
        Assert.AreEqual(0, app.Run(TextWriter.Null));
        CollectionAssert.AreNotEqual(spv, ReadSpv("Test.vert.hlsl"));
    }

    [TestMethod]
    [DataRow("tar")]
    [DataRow("tar.gz")]
    public void TruncatedTarIsWrittenAgain(string outputKind)
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Test.vert.hlsl");
        options.OutputKind = outputKind;
        AssertSuccess(Run(options));
        var tarFile = GetTarFile(outputKind);
        var content = File.ReadAllBytes(tarFile);
        File.WriteAllBytes(tarFile, content[..^12]);

        AssertSuccess(Run(options));

        CollectionAssert.AreEqual(content, File.ReadAllBytes(tarFile));
    }

    [TestMethod]
    public void OutputFileDoesNotMakeCacheUpToDate()
    {
        Write("Test.vert", "#version 450\nvoid main() { gl_Position = vec4(1.0); }\n");
        var options = CreateBatch("Test.vert");
        AssertSuccess(Run(options));
        var outputFile = Path.Combine(_folder, "output.spv");

        // The output file is written even if the batch is up-to-date
        AssertSuccess(Run(options, app => app.OutputFile = outputFile));
        Assert.IsTrue(File.Exists(outputFile));

        options.TargetEnv = "vulkan1.3";
        AssertSuccess(Run(options, app => app.OutputFile = outputFile));
        AssertSuccess(Run(options));

        CollectionAssert.AreEqual(File.ReadAllBytes(outputFile), ReadSpv("Test.vert"));
    }

    [TestMethod]
    [DataRow("\n")]
    [DataRow("!")]
    public void IncompleteDepsFileIsNotUsed(string lastWritten)
    {
        // The local file is searched first, so the deps file lists a missing file after the include
        Directory.CreateDirectory(Path.Combine(_folder, "include"));
        Write("include/factor.hlsl", "#define FACTOR 1.0\n");
        Write("Test.vert.hlsl", "#include \"factor.hlsl\"\nfloat4 main(float4 position : POSITION) : SV_POSITION { return position * FACTOR; }\n");
        var options = CreateBatch("Test.vert.hlsl");
        options.IncludeDirectories.Add("include");
        var result = Run(options, app =>
        {
            var writeAllBytes = app.FileWriteAllBytes;
            app.FileWriteAllBytes = (path, content) =>
            {
                if (!path.EndsWith(".deps"))
                {
                    writeAllBytes(path, content);
                    return;
                }
                writeAllBytes(path, content[..(content.AsSpan().IndexOf((byte)lastWritten[0]) + 1)]);
                throw new IOException("Disk full");
            };
        });
        Assert.AreEqual(1, result.ExitCode);

        // The deps file ends before the missing file: nothing would tell that this one is now included
        Write("factor.hlsl", "#error Found\n");

        Assert.AreEqual(1, Run(options).ExitCode);
    }

    [TestMethod]
    public void TarIsKeptWhenAnotherKindCannotBeWritten()
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Test.vert.hlsl");
        options.OutputKind = "tar";
        AssertSuccess(Run(options));

        options.OutputKind = "tar.gz";
        var result = Run(options, app => app.FileCreate = _ => throw new IOException("Disk full"));

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("Root.Shaders.tar.gz(1): error: Cannot write the archive. Disk full", result.Output);
        Assert.IsTrue(File.Exists(GetTarFile("tar")));
    }

    [TestMethod]
    public void TarThatCannotBeDeletedIsReported()
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Test.vert.hlsl");
        options.OutputKind = "tar";
        AssertSuccess(Run(options));

        options.OutputKind = "tar.gz";
        var result = Run(options, app => app.FileDelete = path =>
        {
            if (path.EndsWith(".tar")) throw new IOException("In use");
            File.Delete(path);
        });

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("Root.Shaders.tar(1): error: Cannot delete the archive. In use", result.Output);
    }

    [TestMethod]
    public void IncludeIsRelativeToFileInCurrentDirectory()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "nested"));
        Write("nested/factor.hlsl", "#define FACTOR 1.0\n");
        Write("nested/Test.vert.hlsl", "#include \"factor.hlsl\"\nfloat4 main(float4 position : POSITION) : SV_POSITION { return position * FACTOR; }\n");
        var options = CreateBatch("nested/Test.vert.hlsl");
        options.InputFiles[0].InputFilePath = "nested/Test.vert.hlsl";

        AssertSuccess(Run(options));
    }

    [TestMethod]
    public void PreprocessingKeepsTar()
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Test.vert.hlsl");
        options.OutputKind = "tar";
        AssertSuccess(Run(options));
        var content = File.ReadAllBytes(GetTarFile("tar"));

        options.CompilerMode = "preprocessor-only";
        AssertSuccess(Run(options));

        CollectionAssert.AreEqual(content, File.ReadAllBytes(GetTarFile("tar")));

        // The archive still contains the shaders that are compiled
        options.CompilerMode = null;
        options.InputFiles[0].CompilerMode = "preprocessor-only";
        Write("Test2.vert.hlsl", VertexShader);
        options.InputFiles.Add(CreateFile("Test2.vert.hlsl"));
        AssertSuccess(Run(options));
        CollectionAssert.AreEqual(new[] { "Test2.vert.hlsl.spv" }, ReadTar("tar"));
    }

    [TestMethod]
    [DataRow("tar")]
    [DataRow("tar.gz")]
    public void TarFollowsInputFiles(string outputKind)
    {
        Write("Test1.vert.hlsl", VertexShader);
        Write("Test2.vert.hlsl", VertexShader);
        var options = CreateBatch("Test1.vert.hlsl", "Test2.vert.hlsl");
        options.OutputKind = outputKind;

        AssertSuccess(Run(options));
        CollectionAssert.AreEqual(new[] { "Test1.vert.hlsl.spv", "Test2.vert.hlsl.spv" }, ReadTar(outputKind));

        // Nothing changes: the archive is not written again
        var tarFile = GetTarFile(outputKind);
        var lastWriteTime = File.GetLastWriteTimeUtc(tarFile);
        AssertSuccess(Run(options));
        Assert.AreEqual(lastWriteTime, File.GetLastWriteTimeUtc(tarFile));

        // A shader is removed: nothing is compiled, but the archive must not contain it anymore
        options.InputFiles.RemoveAt(0);
        AssertSuccess(Run(options));
        CollectionAssert.AreEqual(new[] { "Test2.vert.hlsl.spv" }, ReadTar(outputKind));

        // No shader goes to the archive anymore
        options.OutputKind = "content";
        AssertSuccess(Run(options));
        Assert.IsFalse(File.Exists(tarFile), $"The file `{tarFile}` should have been deleted");
    }

    [TestMethod]
    public void TarContainsDirectoriesAndReplacesOtherKind()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "a", "b"));
        Write("a/b/Test1.vert.hlsl", VertexShader);
        Write("a/Test2.vert.hlsl", VertexShader);
        var options = CreateBatch("a/b/Test1.vert.hlsl", "a/Test2.vert.hlsl");
        options.OutputKind = "tar";
        AssertSuccess(Run(options));
        var expected = new[] { "a/", "a/Test2.vert.hlsl.spv", "a/b/", "a/b/Test1.vert.hlsl.spv" };
        CollectionAssert.AreEqual(expected, ReadTar("tar"));

        options.OutputKind = "tar.gz";
        AssertSuccess(Run(options));
        CollectionAssert.AreEqual(expected, ReadTar("tar.gz"));
        Assert.IsFalse(File.Exists(GetTarFile("tar")));
    }

    [TestMethod]
    public void TarIsUpdatedAfterFailure()
    {
        Write("Test1.vert.hlsl", TwoEntryPoints);
        var options = CreateBatch("Test1.vert.hlsl");
        options.OutputKind = "tar";
        AssertSuccess(Run(options));

        // Test1 is compiled again but Test2 fails: only the error of the shader is reported
        Write("Test2.vert.hlsl", InvalidShader);
        options.EntryPoint = "VSMain";
        options.InputFiles.Add(CreateFile("Test2.vert.hlsl"));
        var result = Run(options);
        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("Test2.vert.hlsl(3): error: ", result.Output);

        // Without Test2, Test1 is up-to-date but the archive must contain its last version
        options.InputFiles.RemoveAt(1);
        AssertSuccess(Run(options));
        using var reader = new TarReader(File.OpenRead(GetTarFile("tar")));
        var entry = reader.GetNextEntry();
        Assert.IsNotNull(entry?.DataStream);
        var content = new MemoryStream();
        entry.DataStream.CopyTo(content);
        CollectionAssert.AreEqual(ReadSpv("Test1.vert.hlsl"), content.ToArray());
    }

    [TestMethod]
    [DataRow("Test.vert.hlsl.cs", "Test_vert_hlsl")]
    [DataRow("Sub Folder/My-Test.frag.cs", "My_Test_frag")]
    [DataRow("2d_blit.frag.cs", "_2d_blit_frag")]
    public void GeneratedCSharpHasValidIdentifier(string path, string expectedName)
    {
        var text = ShaderCompilerHelper.GenerateCSharpFile([3, 2, 35, 7, 255], path, "Root", "Shaders", "Hello");

        Assert.Contains($"public static ReadOnlySpan<byte> {expectedName} => new byte[]", text);
        Assert.Contains("3, 2, 35, 7, 255", text);
        Assert.Contains("/// Hello", text);
    }

    [TestMethod]
    public void GeneratedCSharpWithoutCompression()
    {
        // This text must not change: without the option, a new version of the package gives the same code
        const string expected = """
            using System;

            namespace Root
            {
                internal static partial class Shaders
                {
                    public static partial class Folder
                    {
                        /// <summary>
                        /// Hello
                        /// </summary>
                        #if NET5_0_OR_GREATER || NETSTANDARD2_1
                        public static ReadOnlySpan<byte> Test_vert_hlsl => new byte[]
                        #else
                        public static readonly byte[] Test_vert_hlsl = new byte[]
                        #endif
                        {
                            3, 2, 35, 7, 255
                        };
                    }
                }
            }

            """;

        var text = ShaderCompilerHelper.GenerateCSharpFile([3, 2, 35, 7, 255], "Folder/Test.vert.hlsl.cs", "Root", "Shaders", "Hello");
        Assert.AreEqual(expected.ReplaceLineEndings(), text);
        Assert.AreEqual(text, ShaderCompilerHelper.GenerateCSharpFile([3, 2, 35, 7, 255], "Folder/Test.vert.hlsl.cs", "Root", "Shaders", "Hello", ShaderCompression.None));
    }

    [TestMethod]
    [DataRow("true", ShaderCompression.Zstandard)]
    [DataRow("True", ShaderCompression.Zstandard)]
    [DataRow("zstd", ShaderCompression.Zstandard)]
    [DataRow("gzip", ShaderCompression.GZip)]
    [DataRow("false", ShaderCompression.None)]
    [DataRow(null, ShaderCompression.None)]
    public void CompressionOfBatch(string? option, ShaderCompression expected)
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Test.vert.hlsl");
        options.Compression = option;
        AssertSuccess(Run(options));

        // The file next to it is still the SPIR-V binary
        var spv = ReadSpv("Test.vert.hlsl");
        Assert.AreEqual(0x07230203u, BinaryPrimitives.ReadUInt32LittleEndian(spv));
        var text = File.ReadAllText(Path.Combine(_folder, "cs", "Test.vert.hlsl.cs"));
        CollectionAssert.AreEqual(spv, Decompress(text, expected));
        Assert.AreEqual(ShaderCompilerHelper.GenerateCSharpFile(spv, "Test.vert.hlsl.cs", "Root", "Shaders", null, expected), text);
    }

    [TestMethod]
    public void CompressionOfFileReplacesOneOfBatch()
    {
        var files = new[] { "Test1.vert.hlsl", "Test2.vert.hlsl", "Test3.vert.hlsl" };
        foreach (var file in files)
        {
            Write(file, VertexShader);
        }
        var options = CreateBatch(files);
        options.Compression = "zstd";
        options.InputFiles[1].Compression = "gzip";
        options.InputFiles[2].Compression = "false";
        AssertSuccess(Run(options));

        ShaderCompression[] expected = [ShaderCompression.Zstandard, ShaderCompression.GZip, ShaderCompression.None];
        for (var i = 0; i < files.Length; i++)
        {
            CollectionAssert.AreEqual(ReadSpv(files[i]), Decompress(File.ReadAllText(Path.Combine(_folder, "cs", $"{files[i]}.cs")), expected[i]));
        }

        // Only the shader with another compression is compiled again
        options.InputFiles[1].Compression = "true";
        CollectionAssert.AreEqual(new[] { "Test2.vert.hlsl.cs", "Test2.vert.hlsl.spv", "Test2.vert.hlsl.deps", "CompressedShader.cs" }, Run(options).WrittenFiles);
    }

    [TestMethod]
    public void TypeOfCompressedShadersIsGenerated()
    {
        Write("Test1.vert.hlsl", VertexShader);
        Write("Test2.vert.hlsl", VertexShader);
        var typeFile = Path.Combine(_folder, "cs", "CompressedShader.cs");
        var options = CreateBatch("Test1.vert.hlsl", "Test2.vert.hlsl");
        AssertSuccess(Run(options));
        Assert.IsFalse(File.Exists(typeFile));

        options.Compression = "zstd";
        AssertSuccess(Run(options));
        Assert.AreEqual(ShaderCompilerHelper.GenerateCSharpCompressedShaderFile("Root", "Shaders", true, false), File.ReadAllText(typeFile));
        Assert.IsEmpty(Run(options).WrittenFiles);

        // It has the decoders for all shaders, also for the one that is up-to-date
        options.InputFiles[1].Compression = "gzip";
        AssertSuccess(Run(options));
        Assert.AreEqual(ShaderCompilerHelper.GenerateCSharpCompressedShaderFile("Root", "Shaders", true, true), File.ReadAllText(typeFile));
    }

    [TestMethod]
    [DataRow("content")]
    [DataRow("tar")]
    [DataRow("tar.gz")]
    public void CompressionIsNotUsedByOtherOutputKinds(string outputKind)
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Test.vert.hlsl");
        options.OutputKind = outputKind;
        AssertSuccess(Run(options));

        options.Compression = "zstd";
        var result = Run(options);

        AssertSuccess(result);
        Assert.IsEmpty(result.WrittenFiles);
    }

    [TestMethod]
    [DataRow("output-kind", ValidOptionValues.OutputKind)]
    [DataRow("compiler-mode", "default, preprocessor-and-compile, preprocessor-compile-and-disassemble, preprocessor-only")]
    [DataRow("source-language", ValidOptionValues.SourceLanguage)]
    [DataRow("target-env", ValidOptionValues.TargetEnv)]
    [DataRow("target-spv", ValidOptionValues.TargetSpv)]
    [DataRow("shader-stage", ValidOptionValues.ShaderStage)]
    [DataRow("compression", ValidOptionValues.Compression)]
    public void InvalidOptionOfBatchIsReported(string option, string validValues)
    {
        Write("Test.vert.hlsl", VertexShader);
        var options = CreateBatch("Test.vert.hlsl");
        SetOption(options);
        CheckError("");

        options = CreateBatch("Test.vert.hlsl");
        SetOption(options.InputFiles[0]);
        CheckError($"{options.InputFiles[0].InputFilePath}: ");

        void SetOption(JsonShaderFileOptions target)
        {
            switch (option)
            {
                case "output-kind": target.OutputKind = "invalid"; break;
                case "compiler-mode": target.CompilerMode = "invalid"; break;
                case "source-language": target.SourceLanguage = "invalid"; break;
                case "target-env": target.TargetEnv = "invalid"; break;
                case "target-spv": target.TargetSpv = "invalid"; break;
                case "shader-stage": target.ShaderStage = "invalid"; break;
                case "compression": target.Compression = "invalid"; break;
                default: throw new ArgumentException(option);
            }
        }

        void CheckError(string file)
        {
            var exception = Assert.ThrowsExactly<ArgumentException>(() => Run(options));
            Assert.Contains($"batch.json`: {file}Invalid value `invalid` of the option `{option}`. Valid values are: {validValues}.", exception.Message);
        }
    }

    /// <summary>
    /// Gets the SPIR-V binary from a generated C# file.
    /// </summary>
    private static byte[] Decompress(string text, ShaderCompression compression)
    {
        var lines = text.Split(Environment.NewLine);
        var index = Array.FindIndex(lines, line => line.Trim() == "#endif") + 2;
        var data = lines[index].Split(',').Select(byte.Parse).ToArray();
        if (compression == ShaderCompression.None)
        {
            Assert.AreEqual("};", lines[index + 1].Trim());
            return data;
        }

        using Stream stream = compression == ShaderCompression.GZip
            ? new GZipStream(new MemoryStream(data), CompressionMode.Decompress)
            : new ZstandardStream(new MemoryStream(data), CompressionMode.Decompress);
        var spv = new MemoryStream();
        stream.CopyTo(spv);
        Assert.AreEqual($"}}, {spv.Length});", lines[index + 1].Trim());
        return spv.ToArray();
    }

    private sealed record RunResult(int ExitCode, string Output, List<string> WrittenFiles);

    private RunResult Run(JsonShaderGlobalOptions options, Action<ShaderCompilerApp>? configure = null)
    {
        var batchFile = WriteBatch(options);
        var writtenFiles = new List<string>();
        using var app = new ShaderCompilerApp
        {
            CurrentDirectory = _folder,
            BatchFile = batchFile,
            FileWriteAllBytes = (path, content) =>
            {
                lock (writtenFiles)
                {
                    writtenFiles.Add(Path.GetFileName(path));
                }
                File.WriteAllBytes(path, content);
            }
        };
        configure?.Invoke(app);

        var output = new StringWriter();
        var exitCode = app.Run(output);
        return new RunResult(exitCode, output.ToString(), writtenFiles);
    }

    private string WriteBatch(JsonShaderGlobalOptions options)
    {
        var batchFile = Path.Combine(_folder, "batch.json");
        File.WriteAllText(batchFile, JsonSerializer.Serialize(options, JsonShaderGenerationContext.Default.JsonShaderGlobalOptions));
        return batchFile;
    }

    private static void AssertSuccess(RunResult result) => Assert.AreEqual(0, result.ExitCode, result.Output);

    private JsonShaderGlobalOptions CreateBatch(params string[] files)
    {
        var options = new JsonShaderGlobalOptions
        {
            CacheDirectory = Path.Combine(_folder, "spv"),
            CacheCSharpDirectory = Path.Combine(_folder, "cs"),
            RootNamespace = "Root",
            ClassName = "Shaders",
            OutputKind = "csharp",
            GenerateDepsFile = true,
            Incremental = true,
        };
        options.InputFiles.AddRange(files.Select(CreateFile));
        return options;
    }

    private JsonShaderFile CreateFile(string file) => new()
    {
        InputFilePath = Path.Combine(_folder, file),
        OutputSpvPath = $"{file}.spv",
        OutputDepsPath = $"{file}.deps",
        OutputCsPath = $"{file}.cs",
    };

    private void Write(string file, string content) => File.WriteAllText(Path.Combine(_folder, file), content);

    private byte[] ReadSpv(string file) => File.ReadAllBytes(Path.Combine(_folder, "spv", $"{file}.spv"));

    private string GetTarFile(string extension) => Path.Combine(_folder, "spv", $"Root.Shaders.{extension}");

    private string[] ReadTar(string extension)
    {
        using var stream = File.OpenRead(GetTarFile(extension));
        using var reader = new TarReader(extension == "tar.gz" ? new GZipStream(stream, CompressionMode.Decompress) : stream);
        var names = new List<string>();
        while (reader.GetNextEntry() is { } entry)
        {
            names.Add(entry.Name);
        }
        return names.ToArray();
    }

    /// <summary>
    /// Gets the name of the entry point declared by a SPIR-V module.
    /// </summary>
    private static string GetEntryPoint(byte[] spv)
    {
        const int headerSize = 5 * sizeof(uint);
        const int opEntryPoint = 15;

        for (var offset = headerSize; offset < spv.Length;)
        {
            var instruction = BinaryPrimitives.ReadUInt32LittleEndian(spv.AsSpan(offset));
            if ((instruction & 0xFFFF) == opEntryPoint)
            {
                // OpEntryPoint, execution model, id of the function, then the name
                var name = spv.AsSpan(offset + 3 * sizeof(uint));
                return System.Text.Encoding.UTF8.GetString(name[..name.IndexOf((byte)0)]);
            }
            offset += (int)(instruction >> 16) * sizeof(uint);
        }

        return string.Empty;
    }
}

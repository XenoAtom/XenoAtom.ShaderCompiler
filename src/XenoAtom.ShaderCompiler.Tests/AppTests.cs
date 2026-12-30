// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using XenoAtom.CommandLine;

namespace XenoAtom.ShaderCompiler.Tests;

[TestClass]
public class AppTests : VerifyBase
{
    [TestMethod]
    public async Task TestHelp()
    {
        var (result, stdOut, stdErr) = await RunApp(new[] { "--help" });
        Assert.AreEqual(0, result);
        await Verify(stdOut, SharedVerify.CreateVerifySettings());
    }

    [TestMethod]
    public async Task TestMissingInput()
    {
        var (result, stdOut, stdErr) = await RunApp([]);
        Assert.AreNotEqual(0, result);
        Assert.AreEqual(string.Empty, stdOut);
        await Verify(stdErr, SharedVerify.CreateVerifySettings());
    }

    [TestMethod]
    public async Task TestSimple()
    {
        var outputFile = Path.Combine(GetOutputFolderForTest(), "Test.vert.spv");
        var (result, stdOut, stdErr) = await RunApp(
        [
            Path.Combine(GetInputFolderForTest(), "Test.vert.hlsl"),
            "-o", outputFile
        ]);
        Assert.AreEqual(0, result);
        Assert.AreEqual(string.Empty, stdOut);
        Assert.AreEqual(string.Empty, stdErr);

        var fileInfo = new FileInfo(outputFile);
        Assert.IsTrue(fileInfo.Exists, $"The file `{outputFile}` should exist");
        Assert.AreNotEqual(0, fileInfo.Length, $"Expecting a non zero file output `{outputFile}`");
    }

    [TestMethod]
    public async Task TestWithOptions()
    {
        var outputFile = Path.Combine(GetOutputFolderForTest(), "Test.spv");
        var (result, stdOut, stdErr) = await RunApp(
        [
            Path.Combine(GetInputFolderForTest(), "Test.hlsl"),
            "-o", outputFile,
            "--shader-stage", "vertex",
            "--target-env", "vulkan1.2",
            "--target-spv", "spv1.3",
            "-x", "hlsl",
            "--invert-y",
            "--entry-point", "VSMain",
            "--max-thread-count", "1",
            "-O0",
            "--hlsl-16bit-types",
            "--hlsl-offsets",
            "--auto-map-locations",
            "--auto-bind-uniforms",
            "-DDEFAULT_VALUE=1.0",
            "-DOTHER_VALUE",
        ]);
        Assert.AreEqual(string.Empty, stdOut);
        Assert.AreEqual(string.Empty, stdErr);
        Assert.AreEqual(0, result);

        var fileInfo = new FileInfo(outputFile);
        Assert.IsTrue(fileInfo.Exists, $"The file `{outputFile}` should exist");
        Assert.AreNotEqual(0, fileInfo.Length, $"Expecting a non zero file output `{outputFile}`");
    }

    [TestMethod]
    public async Task TestPostProcessorOnly()
    {
        var (result, stdOut, stdErr) = await RunApp(
        [
            Path.Combine(GetInputFolderForTest(), "Test.hlsl"),
            "--entry-point", "VSMain",
            "--shader-stage", "vertex",
            "-DDEFAULT_VALUE=256.0",
            "-E",
        ]);
        Assert.AreEqual(string.Empty, stdErr);
        Assert.AreEqual(0, result);

        await Verify(stdOut, SharedVerify.CreateVerifySettings());
    }

    [TestMethod]
    public async Task TestDisassembly()
    {
        var outputFile = Path.Combine(GetOutputFolderForTest(), "Test.spvasm");
        var (result, stdOut, stdErr) = await RunApp(
        [
            Path.Combine(GetInputFolderForTest(), "Test.hlsl"),
            "--entry-point", "VSMain",
            "--shader-stage", "vertex",
            "-DDEFAULT_VALUE=256.0",
            "-o", outputFile,
            "-S",
        ]);
        Assert.AreEqual(string.Empty, stdErr);
        Assert.AreEqual(0, result);

        var fileInfo = new FileInfo(outputFile);
        Assert.IsTrue(fileInfo.Exists, $"The file `{outputFile}` should exist");
        var fileContent = File.ReadAllText(outputFile);
        await Verify(fileContent, SharedVerify.CreateVerifySettings());
    }

    [TestMethod]
    public async Task TestDisassembly2()
    {
        var (result, stdOut, stdErr) = await RunApp(
        [
            Path.Combine(GetInputFolderForTest(), "Test.hlsl"),
            "--entry-point", "VSMain",
            "--shader-stage", "vertex",
            "-DDEFAULT_VALUE=256.0",
            "-S",
        ]);
        Assert.AreEqual(string.Empty, stdErr);
        Assert.AreEqual(0, result);

        var outputFile = Path.Combine(GetInputFolderForTest(), "Test.spvasm");
        var fileInfo = new FileInfo(outputFile);
        Assert.IsTrue(fileInfo.Exists, $"The file `{outputFile}` should exist");
        var fileContent = File.ReadAllText(outputFile);
        await Verify(fileContent, SharedVerify.CreateVerifySettings());
    }
    
    [TestMethod]
    public async Task TestIncludeDirectories()
    {
        var outputFile = Path.Combine(GetOutputFolderForTest(), "Test.spv");
        var (result, stdOut, stdErr) = await RunApp(
        [
            Path.Combine(GetInputFolderForTest(), "TestWithIncludes.vert.hlsl"),
            "-I", Path.Combine(AppContext.BaseDirectory, "Projects", "Shared"),
            "--shader-stage", "vertex",
            "-o", outputFile
        ]);
        Assert.AreEqual(string.Empty, stdOut);
        Assert.AreEqual(string.Empty, stdErr);
        Assert.AreEqual(0, result);

        var fileInfo = new FileInfo(outputFile);
        Assert.IsTrue(fileInfo.Exists, $"The file `{outputFile}` should exist");
        Assert.AreNotEqual(0, fileInfo.Length, $"Expecting a non zero file output `{outputFile}`");
    }

    [TestMethod]
    public async Task TestOptimizationLevels()
    {
        var folder = GetOutputFolderForTest();
        var input = Path.Combine(folder, "Test.frag");
        // The copy of a structure with an array is optimized differently for the performance and for the size
        await File.WriteAllTextAsync(input, """
            #version 450
            layout(location = 0) in vec4 a;
            layout(location = 0) out vec4 c;
            layout(set = 0, binding = 0) uniform U { mat4 m[4]; vec4 w[8]; int n; } u;
            struct S { vec4 x; vec4 y[8]; float z; };
            S g(int i) { S s; s.x = a; s.y = u.w; s.z = float(i); return s; }
            void main() { S s = g(u.n); S t = s; t.y[u.n] = a; c = t.y[1] + s.x * t.z; }
            """, TestContext.CancellationToken);

        var defaultLevel = await Compile([]);
        var performance = await Compile(["-O"]);
        var zero = await Compile(["-O0"]);
        var size = await Compile(["-Os"]);

        CollectionAssert.AreEqual(defaultLevel, performance);
        // Without optimization, the module keeps the function and the debug names
        Assert.IsGreaterThan(performance.Length, zero.Length);
        Assert.IsLessThan(performance.Length, size.Length);

        async Task<byte[]> Compile(string[] options)
        {
            var output = Path.Combine(folder, "Test.spv");
            var (result, stdOut, stdErr) = await RunApp([input, "-o", output, .. options]);
            Assert.AreEqual(0, result, stdOut + stdErr);
            return await File.ReadAllBytesAsync(output, TestContext.CancellationToken);
        }
    }

    [TestMethod]
    public async Task TestWarning()
    {
        var folder = GetOutputFolderForTest();
        var input = Path.Combine(folder, "Test.vert");
        var output = Path.Combine(folder, "Test.spv");
        await File.WriteAllTextAsync(input, "#version 450\n#extension GL_NOT_THERE : warn\nvoid main() { gl_Position = vec4(1.0); }\n", TestContext.CancellationToken);

        var (result, stdOut, stdErr) = await RunApp([input, "-o", output]);

        Assert.AreEqual(0, result);
        Assert.AreEqual($"{input}(2): warning: '#extension' : extension not supported: GL_NOT_THERE{Environment.NewLine}", stdErr);
        Assert.AreEqual(string.Empty, stdOut);
        Assert.IsTrue(File.Exists(output));
    }

    [TestMethod]
    [DataRow("--compression", "zstd")]
    [DataRow("--compression=zstd", "zstd")]
    [DataRow("--compression=gzip", "gzip")]
    [DataRow("--compression=false", null)]
    public async Task TestCompressionOfBatch(string option, string? expectedCompression)
    {
        var folder = GetOutputFolderForTest(option.Replace('=', '_'));
        var batchFile = Path.Combine(folder, "batch.json");
        var options = new JsonShaderGlobalOptions { CacheDirectory = folder, CacheCSharpDirectory = folder, OutputKind = "csharp" };
        options.InputFiles.Add(new JsonShaderFile { InputFilePath = Path.Combine(GetInputFolderForTest(), "Test.vert.hlsl"), OutputSpvPath = "Test.spv", OutputCsPath = "Test.cs" });
        await File.WriteAllTextAsync(batchFile, JsonSerializer.Serialize(options, JsonShaderGenerationContext.Default.JsonShaderGlobalOptions), TestContext.CancellationToken);

        var (result, stdOut, stdErr) = await RunApp(["--batch", batchFile, option]);

        Assert.AreEqual(0, result, stdOut + stdErr);
        var text = await File.ReadAllTextAsync(Path.Combine(folder, "Test.cs"), TestContext.CancellationToken);
        // The first bytes of a zstd frame, of a gzip file and of a SPIR-V binary
        Assert.Contains(expectedCompression switch { "zstd" => " 40, 181, 47, 253, ", "gzip" => " 31, 139, 8, ", _ => " 3, 2, 35, 7, " }, text);
    }

    [TestMethod]
    public async Task TestCompressionWithoutBatch()
    {
        var output = Path.Combine(GetOutputFolderForTest(), "Test.spv");
        var (result, _, stdErr) = await RunApp([Path.Combine(GetInputFolderForTest(), "Test.vert.hlsl"), "-o", output, "--compression"]);

        Assert.AreNotEqual(0, result);
        Assert.Contains("--batch", stdErr);
        Assert.IsFalse(File.Exists(output));
    }

    [TestMethod]
    [DataRow("--target-env", "Invalid value `invalid` of the option `--target-env`. Valid values are: opengl, ")]
    [DataRow("--target-spv", "Invalid value `invalid` of the option `--target-spv`. Valid values are: spv1.0, ")]
    [DataRow("--shader-stage", "Invalid value `invalid` of the option `--shader-stage`. Valid values are: anyhit, ")]
    [DataRow("-x", "Invalid value `invalid` of the option `-x`. Valid values are: glsl, hlsl.")]
    [DataRow("--compression", "Invalid value `invalid` of the option `--compression`. Valid values are: true, zstd, gzip, false.")]
    public async Task TestInvalidOptionValue(string option, string expectedError)
    {
        var (result, _, stdErr) = await RunApp([Path.Combine(GetInputFolderForTest(), "Test.vert.hlsl"), $"{option}=invalid"]);

        Assert.AreNotEqual(0, result);
        Assert.Contains(expectedError, stdErr);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TestInvalidOptionValueInBatch(bool isShaderOption)
    {
        var folder = GetOutputFolderForTest(isShaderOption.ToString());
        var batchFile = Path.Combine(folder, "batch.json");
        var options = new JsonShaderGlobalOptions { CacheDirectory = folder, OutputKind = "content" };
        var shader = new JsonShaderFile { InputFilePath = Path.Combine(GetInputFolderForTest(), "Test.vert.hlsl"), OutputSpvPath = "Test.spv" };
        options.InputFiles.Add(shader);
        JsonShaderFileOptions invalidOptions = isShaderOption ? shader : options;
        invalidOptions.TargetEnv = "invalid";
        await File.WriteAllTextAsync(batchFile, JsonSerializer.Serialize(options, JsonShaderGenerationContext.Default.JsonShaderGlobalOptions), TestContext.CancellationToken);

        var (result, _, stdErr) = await RunApp(["--batch", batchFile]);

        Assert.AreNotEqual(0, result);
        Assert.Contains($"Error in the batch file `{batchFile}`: {(isShaderOption ? $"{shader.InputFilePath}: " : "")}Invalid value `invalid` of the option `target-env`. Valid values are: opengl, ", stdErr);
    }

    [TestMethod]
    public async Task TestMissingInputFile()
    {
        var input = Path.Combine(GetOutputFolderForTest(), "Missing.vert.hlsl");
        var (result, stdOut, stdErr) = await RunApp([input]);
        Assert.AreEqual(1, result);
        Assert.Contains($"{input}(1): error: ", stdErr);
        Assert.AreEqual(string.Empty, stdOut);
    }

    private string GetInputFolderForTest()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "AppTests");
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        return folder;
    }

    private string GetOutputFolderForTest(string suffix = "")
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "AppTests", $"output_{TestContext.TestName}{suffix}");
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
        Directory.CreateDirectory(folder);
        return folder;
    }
    
    private async ValueTask<(int Result, string StandardOutput, string StandardError)> RunApp(string[] args)
    {
        var app = ShaderCompilerProgram.CreateCommandApp();

        var writerStdOut = new StringWriter();
        var writerStdErr = new StringWriter();

        var result = await app.RunAsync(args, new CommandRunConfig()
        {
            Out = writerStdOut,
            Error = writerStdErr
        });

        return (result, writerStdOut.ToString(), writerStdErr.ToString());
    }
}
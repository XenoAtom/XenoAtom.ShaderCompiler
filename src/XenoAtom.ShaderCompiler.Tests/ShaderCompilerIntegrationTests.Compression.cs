// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.ShaderCompiler.Tests;

/// <summary>
/// Tests of the compression of the shaders embedded in C#.
/// </summary>
public partial class ShaderCompilerIntegrationTests
{
    // A type in the test project, because reflection cannot call the members of a ref struct
    private const string CompressedShaderUsage = """
        using System;

        public static class Usage
        {
            public static byte[] Decompress(string name)
            {
                var shader = Get(name);
                var spirv = shader.Decompress();
                if (spirv.Length != shader.Length) throw new InvalidOperationException("Invalid length");
                return spirv;
            }

            public static int DecompressTo(string name, byte[] destination) => Get(name).Decompress(destination);

            private static ROOT.CompiledShaders.CompressedShader Get(string name)
            {
                switch (name)
                {
                    case "Test1": return ROOT.CompiledShaders.Test1_vert_hlsl;
                    case "Test2": return ROOT.CompiledShaders.Test2_vert_hlsl;
                    default: throw new ArgumentException(name);
                }
            }
        }
        """;

    [TestMethod]
    [DataRow("true", "true")]
    [DataRow("zstd", "zstd")]
    [DataRow("gzip", "gzip")]
    [DataRow("zstd", "gzip")]
    public void CompressedShaders(string compression1, string compression2)
    {
        var project = ProjectContext.Create($"Compressed_{compression1}_{compression2}", $"""
            <PropertyGroup>
              <ShaderCompilerOption_compression>{compression1}</ShaderCompilerOption_compression>
              <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
              <GenerateDocumentationFile>true</GenerateDocumentationFile>
              <NoWarn>$(NoWarn);CS1591</NoWarn>
            </PropertyGroup>
            <ItemGroup>
              <ShaderCompile Update="Test2.vert.hlsl" ShaderCompilerOption_compression="{(compression1 == compression2 ? "" : compression2)}"/>
              <ShaderCompile Update="Test3.vert.hlsl" ShaderCompilerOption_compression="false"/>
            </ItemGroup>
            """);
        project.WriteAllText("Test1.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Test2.vert.hlsl", ShaderHlsl2);
        project.WriteAllText("Test3.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Usage.cs", CompressedShaderUsage.Replace("ROOT", project.Name));

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);

        using (var shaderLoaderContext = project.LoadAssembly())
        {
            CheckCompressedShaders(shaderLoaderContext, project.GetShaderCompilerIntermediateOutputFolder());
            shaderLoaderContext.AssertShader(shaderLoaderContext.LoadCompiledShaders(), "Test3_vert_hlsl");
        }

        project.BuildAndCheck(TaskExecutedWithNoCompile);
    }

    [TestMethod]
    public void CompressedShadersInOlderTargetFrameworks()
    {
        // These frameworks use the code for .NET Framework, for the frameworks with spans, and for .NET 11
        string[] targetFrameworks = ["netstandard2.0", "netstandard2.1", "net8.0", "net11.0"];
        var project = ProjectContext.Create("CompressedOlder", $"""
            <PropertyGroup>
              <TargetFramework></TargetFramework>
              <TargetFrameworks>{string.Join(";", targetFrameworks)}</TargetFrameworks>
              <Nullable>disable</Nullable>
              <ImplicitUsings>disable</ImplicitUsings>
              <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
              <ShaderCompilerOption_compression>gzip</ShaderCompilerOption_compression>
            </PropertyGroup>
            """);
        project.WriteAllText("Test1.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Test2.vert.hlsl", ShaderHlsl2);
        project.WriteAllText("Usage.cs", CompressedShaderUsage.Replace("ROOT", project.Name));

        var result = project.Build();

        Assert.IsTrue(result.Success, result.Output);
        foreach (var targetFramework in targetFrameworks)
        {
            using var shaderLoaderContext = project.LoadAssembly(targetFramework: targetFramework);
            CheckCompressedShaders(shaderLoaderContext, Path.Combine(project.ProjectFolder, "obj", "Debug", targetFramework, "ShaderCompiler"));

            // A null array is an empty span, but .NET Framework has no spans
            var expectedException = targetFramework == "netstandard2.0" ? typeof(ArgumentNullException) : typeof(ArgumentException);
            var decompressTo = shaderLoaderContext.LoadCompiledShaders("Usage").GetMethod("DecompressTo")!.CreateDelegate<Func<string, byte[]?, int>>();
            var exception = Assert.Throws<ArgumentException>(() => decompressTo("Test1", null));
            Assert.AreEqual(expectedException, exception.GetType());
        }
    }

    [TestMethod]
    [DataRow("true")]
    [DataRow("zstd")]
    public void ZstandardWithOlderTargetFrameworkIsReported(string compression)
    {
        var project = ProjectContext.Create($"ZstandardOlder_{compression}", $"""
            <PropertyGroup>
              <TargetFramework></TargetFramework>
              <TargetFrameworks>net8.0;net11.0</TargetFrameworks>
              <ShaderCompilerOption_compression>{compression}</ShaderCompilerOption_compression>
              <ShaderCompilerOption_compression Condition="'$(TargetFramework)' == 'net8.0'">$(CompressionOfNet8)</ShaderCompilerOption_compression>
              <ShaderCompilerOption_compression Condition="'$(ShaderCompilerOption_compression)' == ''">{compression}</ShaderCompilerOption_compression>
            </PropertyGroup>
            """);
        project.WriteAllText("Test1.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Test2.vert.hlsl", ShaderHlsl1);

        var result = project.Build();

        Assert.IsFalse(result.Success, "The build should have failed");
        // The console repeats the errors at the end
        var errors = result.Output.Split('\n').Where(line => line.Contains("error")).Select(line => line.Trim()).Distinct().ToList();
        Assert.HasCount(1, errors, result.Output);
        Assert.Contains("requires .NET 11 or later, but the project targets `.NETCoreApp,Version=v8.0`. Set `ShaderCompilerOption_compression` to `gzip`", errors[0]);

        // A method for each target framework
        result = project.Build("-p:CompressionOfNet8=gzip");
        Assert.IsTrue(result.Success, result.Output);
    }

    [TestMethod]
    public void OnlyShaderWithOtherCompressionIsCompiledAgain()
    {
        var project = ProjectContext.Create("OtherCompression", """
            <PropertyGroup>
              <Compression>zstd</Compression>
            </PropertyGroup>
            <ItemGroup>
              <ShaderCompile Update="Test2.vert.hlsl" ShaderCompilerOption_compression="$(Compression)"/>
            </ItemGroup>
            """);
        project.WriteAllText("Test1.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Test2.vert.hlsl", ShaderHlsl1);
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        var csFile1 = project.GetGeneratedCSharpFile("Test1.vert.hlsl");
        var csFile2 = project.GetGeneratedCSharpFile("Test2.vert.hlsl");
        var time1 = File.GetLastWriteTimeUtc(csFile1);
        var content2 = File.ReadAllText(csFile2);

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile, "-p:Compression=gzip");
        Assert.AreEqual(time1, File.GetLastWriteTimeUtc(csFile1));
        Assert.AreNotEqual(content2, File.ReadAllText(csFile2));
        project.BuildAndCheck(TaskExecutedWithNoCompile, "-p:Compression=gzip");

        // The same input gives the same bytes
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        Assert.AreEqual(content2, File.ReadAllText(csFile2));
    }

    [TestMethod]
    [DataRow("content")]
    [DataRow("tar")]
    [DataRow("tar.gz")]
    public void CompressionOfOtherOutputKind(string outputKind)
    {
        // The property is for the shaders that can be compressed, also with a framework that has no zstd
        var project = ProjectContext.Create($"CompressionOf_{outputKind}", $"""
            <PropertyGroup>
              <TargetFramework>net8.0</TargetFramework>
              <ShaderCompilerOption_output_kind>{outputKind}</ShaderCompilerOption_output_kind>
              <ShaderCompilerOption_compression>true</ShaderCompilerOption_compression>
            </PropertyGroup>
            <ItemGroup>
              <ShaderCompile Update="Test.vert.hlsl" ShaderCompilerOption_compression="$(CompressionOfItem)"/>
            </ItemGroup>
            """);
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);

        // The metadata asks for something that is not possible
        var result = project.Build("-p:CompressionOfItem=gzip");
        Assert.IsFalse(result.Success, "The build should have failed");
        Assert.Contains($"cannot be compressed with the output kind `{outputKind}`", result.Output);
    }

    [TestMethod]
    public void InvalidCompressionIsReportedAsBuildError()
    {
        var project = ProjectContext.Create("InvalidCompression", """<ItemGroup><ShaderCompile Update="Test.vert.hlsl" ShaderCompilerOption_compression="lzma"/></ItemGroup>""");
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);

        var result = project.Build();

        Assert.IsFalse(result.Success, "The build should have failed");
        Assert.Contains("Invalid compression `lzma`. Valid values are: true, zstd, gzip, false.", result.Output);
        Assert.DoesNotContain("MSB4018", result.Output); // The task must not throw
    }

    [TestMethod]
    public void CompressedShaderBeforeFirstBuildInIDE()
    {
        // The IDE shows the members of the shaders before they are compiled, so the code that uses them has no error
        var project = ProjectContext.Create("CompressedInIDE", """
            <PropertyGroup>
              <ShaderCompilerOption_compression>true</ShaderCompilerOption_compression>
              <ShaderCompilerGlobalOption_test_empty_source_generator>true</ShaderCompilerGlobalOption_test_empty_source_generator>
            </PropertyGroup>
            """);
        project.WriteAllText("Test1.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Test2.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Usage.cs", CompressedShaderUsage.Replace("ROOT", project.Name));

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
    }

    [TestMethod]
    [DataRow("zstd")]
    [DataRow("false")]
    public void CompressionChangedByTarget(string compression)
    {
        // The items of the source generator are created before this target, so they still have the option of the project
        var project = ProjectContext.Create($"CompressionByTarget_{compression}", $"""
            <PropertyGroup>
              <ShaderCompilerOption_compression>{compression}</ShaderCompilerOption_compression>
            </PropertyGroup>
            <Target Name="SetCompression" BeforeTargets="ShaderCompileRetrieveDependencies">
              <ItemGroup>
                <ShaderCompile>
                  <ShaderCompilerOption_compression>gzip</ShaderCompilerOption_compression>
                </ShaderCompile>
              </ItemGroup>
            </Target>
            """);
        project.WriteAllText("Test1.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Test2.vert.hlsl", ShaderHlsl2);
        project.WriteAllText("Usage.cs", CompressedShaderUsage.Replace("ROOT", project.Name));

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);

        using var shaderLoaderContext = project.LoadAssembly();
        CheckCompressedShaders(shaderLoaderContext, project.GetShaderCompilerIntermediateOutputFolder());
    }

    [TestMethod]
    [DataRow("net11.0", "gzip", "false")]
    [DataRow("net11.0", "false", "gzip")]
    [DataRow("net8.0", "gzip", "zstd")]
    public void CompressionChangedInIDE(string targetFramework, string compression, string newCompression)
    {
        // The IDE compiles the C# code without the target that compiles the shaders, so with the files of the last build
        var project = ProjectContext.Create($"CompressionInIDE_{compression}_{newCompression}", $"""
            <PropertyGroup>
              <TargetFramework>{targetFramework}</TargetFramework>
              <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
            </PropertyGroup>
            """);
        project.WriteAllText("Test1.vert.hlsl", ShaderHlsl1);
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile, $"-p:ShaderCompilerOption_compression={compression}");

        var result = project.Build("-t:Compile", "-p:DesignTimeBuild=true", $"-p:ShaderCompilerOption_compression={newCompression}");
        Assert.IsTrue(result.Success, result.Output);
    }

    [TestMethod]
    [DataRow("Hint", "CompressedShader.g")]
    [DataRow("Exception", "ArgumentException/Test.vert.hlsl")]
    public void CompressedShaderWithSpecialName(string name, string link)
    {
        var project = ProjectContext.Create($"SpecialName_{name}", $"""
            <PropertyGroup>
              <TargetFrameworks>net8.0;net11.0</TargetFrameworks>
              <TargetFramework></TargetFramework>
              <ShaderCompilerOption_compression>gzip</ShaderCompilerOption_compression>
            </PropertyGroup>
            <ItemGroup>
              <ShaderCompile Update="Test.vert.hlsl" Link="{link}"/>
            </ItemGroup>
            """);
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);

        var result = project.Build();

        Assert.IsTrue(result.Success, result.Output);
        Assert.DoesNotContain("CS8785", result.Output);
    }

    private static void CheckCompressedShaders(ProjectAssemblyLoadContext shaderLoaderContext, string spvFolder)
    {
        var usage = shaderLoaderContext.LoadCompiledShaders("Usage");
        var decompress = usage.GetMethod("Decompress")!.CreateDelegate<Func<string, byte[]>>();
        var decompressTo = usage.GetMethod("DecompressTo")!.CreateDelegate<Func<string, byte[], int>>();

        foreach (var name in new[] { "Test1", "Test2" })
        {
            var expected = File.ReadAllBytes(Path.Combine(spvFolder, $"{name}.vert.hlsl.spv"));
            CollectionAssert.AreEqual(expected, decompress(name));

            // The destination can be longer, and what follows the shader is not changed
            var destination = Enumerable.Repeat((byte)0xCC, expected.Length + 10).ToArray();
            Assert.AreEqual(expected.Length, decompressTo(name, destination));
            CollectionAssert.AreEqual(expected, destination[..expected.Length]);
            Assert.IsTrue(destination[expected.Length..].All(x => x == 0xCC));

            var exception = Assert.ThrowsExactly<ArgumentException>(() => decompressTo(name, new byte[expected.Length - 1]));
            Assert.AreEqual("destination", exception.ParamName);
        }
    }
}

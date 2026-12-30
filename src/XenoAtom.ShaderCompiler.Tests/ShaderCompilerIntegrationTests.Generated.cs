// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Formats.Tar;

namespace XenoAtom.ShaderCompiler.Tests;

/// <summary>
/// Tests of the MSBuild integration on projects created by the tests.
/// </summary>
public partial class ShaderCompilerIntegrationTests
{
    private const string ShaderWithWarning = """
                                             #version 450
                                             #extension GL_NOT_THERE : warn
                                             void main() { gl_Position = vec4(1.0); }
                                             """;

    private const string ShaderWithoutStage = """
                                              float4 main(float2 pos : POSITION) : SV_POSITION
                                              {
                                                  return float4(pos, 0, 1);
                                              }
                                              """;

    private const string ShaderGeom1 = """
                                       #version 450
                                       layout(triangles) in;
                                       layout(triangle_strip, max_vertices = 3) out;
                                       void main()
                                       {
                                           for (int i = 0; i < 3; i++)
                                           {
                                               gl_Position = gl_in[i].gl_Position;
                                               EmitVertex();
                                           }
                                           EndPrimitive();
                                       }
                                       """;

    [TestMethod]
    [DataRow("LinkedShader", "../LinkedShaders", """Link="Linked/Test.vert.hlsl" """, "Linked")]
    [DataRow("LinkedShaderWithParent", "../LinkedShaders", """Link="../../Linked/Test.vert.hlsl" """, "Linked")]
    [DataRow("LinkedShaderNotCanonical", "../LinkedShaders", """Link="Folder/../../Linked/./Test.vert.hlsl" """, "Linked")]
    [DataRow("ShaderOutside", "../OutsideShaders", "", "OutsideShaders")]
    [DataRow("ShaderFarOutside", "../../OutsideShaders", "", "OutsideShaders")]
    [DataRow("ShaderWithAbsolutePath", "$(MSBuildProjectDirectory)/../OutsideShaders", "", "OutsideShaders")]
    [DataRow("ShaderInsideWithAbsolutePath", "$(MSBuildProjectDirectory)/Inside", "", "Inside")]
    public void ShaderOfAnotherFolder(string projectName, string folder, string attributes, params string[] expectedTypes)
    {
        folder = $"{folder}/{projectName}";
        expectedTypes = attributes.Length == 0 ? [..expectedTypes, projectName] : expectedTypes;
        // All the kinds of output use the same path
        var project = ProjectContext.Create(projectName, $"""
            <PropertyGroup>
              <EnableDefaultShaderCompileItems>false</EnableDefaultShaderCompileItems>
            </PropertyGroup>
            <ItemGroup>
              <ShaderCompile Include="{folder}/Test.vert.hlsl" {attributes}/>
              <ShaderCompile Include="{folder}/Content.vert.hlsl" {attributes.Replace("Test.", "Content.")} ShaderCompilerOption_output_kind="content"/>
              <ShaderCompile Include="{folder}/Tar.vert.hlsl" {attributes.Replace("Test.", "Tar.")} ShaderCompilerOption_output_kind="tar"/>
            </ItemGroup>
            """);
        var sourceFolder = Path.GetFullPath(Path.Combine(project.ProjectFolder, folder.Replace("$(MSBuildProjectDirectory)", project.ProjectFolder)));
        foreach (var name in new[] { "Test", "Content", "Tar" })
        {
            project.WriteAllText(Path.Combine(sourceFolder, $"{name}.vert.hlsl"), ShaderHlsl1);
        }

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);

        using (var shaderLoaderContext = project.LoadAssembly())
        {
            var type = shaderLoaderContext.LoadCompiledShaders();
            foreach (var expectedType in expectedTypes)
            {
                type = type.GetNestedType(expectedType);
                Assert.IsNotNull(type, $"The type `{expectedType}` was not found");
            }
            shaderLoaderContext.AssertShader(type, "Test_vert_hlsl");
        }

        var expectedFolder = string.Join("/", expectedTypes);
        Assert.IsTrue(File.Exists(Path.Combine(project.GetBinaryFolder(), expectedFolder, "Content.vert.hlsl.spv")));
        using (var tarReader = new TarReader(File.OpenRead(Path.Combine(project.GetBinaryFolder(), $"{projectName}.CompiledShaders.tar"))))
        {
            var entries = new List<string>();
            while (tarReader.GetNextEntry() is { } entry)
            {
                entries.Add(entry.Name);
            }
            Assert.AreEqual($"{expectedFolder}/Tar.vert.hlsl.spv", entries[^1]);
        }
        Assert.HasCount(3, Directory.GetFiles(sourceFolder), "An output was written in the folder of the sources");

        project.BuildAndCheck(TaskExecutedWithNoCompile);
    }

    [TestMethod]
    public void AnotherSourceForSameLinkIsCompiled()
    {
        const string content = """<ItemGroup><ShaderCompile Include="$(ShaderFile)" Link="Test.vert.hlsl"/></ItemGroup>""";
        var project = ProjectContext.Create("AnotherSource", content);
        project.WriteAllText("New/Test1.hlsl", ShaderHlsl1);
        project.WriteAllText("Old/Test2.hlsl", ShaderHlsl2);
        File.SetLastWriteTimeUtc(Path.Combine(project.ProjectFolder, "Old", "Test2.hlsl"), DateTime.UtcNow.AddDays(-1));
        var spvFile = Path.Combine(project.GetShaderCompilerIntermediateOutputFolder(), "Test.vert.hlsl.spv");

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile, "-p:ShaderFile=New/Test1.hlsl");
        var spv = File.ReadAllBytes(spvFile);
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile, "-p:ShaderFile=Old/Test2.hlsl");

        CollectionAssert.AreNotEqual(spv, File.ReadAllBytes(spvFile));
    }

    [TestMethod]
    [DataRow("csharp", "PrepareForBuild")]
    [DataRow("content", "PrepareForBuild")]
    [DataRow("csharp", "ShaderCompileRetrieveDependencies")]
    public void ShaderAddedByTarget(string outputKind, string beforeTarget)
    {
        var project = ProjectContext.Create($"AddedByTarget_{outputKind}_{beforeTarget}", $"""
            <PropertyGroup>
              <ShaderCompilerOption_output_kind>{outputKind}</ShaderCompilerOption_output_kind>
            </PropertyGroup>
            <Target Name="AddShaders" BeforeTargets="{beforeTarget}">
              <ItemGroup>
                <ShaderCompile Include="../AddedShaders/{outputKind}_{beforeTarget}/Test1.vert.hlsl" Link="Folder/Test1.vert.hlsl"/>
                <ShaderCompile Include="../AddedShaders/{outputKind}_{beforeTarget}/Test2.vert.hlsl"/>
              </ItemGroup>
            </Target>
            """);
        if (beforeTarget == "ShaderCompileRetrieveDependencies")
        {
            // This target only runs when the project already has a shader
            project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);
        }
        project.WriteAllText($"../AddedShaders/{outputKind}_{beforeTarget}/Test1.vert.hlsl", ShaderHlsl1);
        project.WriteAllText($"../AddedShaders/{outputKind}_{beforeTarget}/Test2.vert.hlsl", ShaderHlsl1);

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);

        if (outputKind == "content")
        {
            Assert.IsTrue(File.Exists(Path.Combine(project.GetBinaryFolder(), "Folder", "Test1.vert.hlsl.spv")));
            Assert.IsTrue(File.Exists(Path.Combine(project.GetBinaryFolder(), "AddedShaders", $"{outputKind}_{beforeTarget}", "Test2.vert.hlsl.spv")));
        }
        else
        {
            using var shaderLoaderContext = project.LoadAssembly();
            var type = shaderLoaderContext.LoadCompiledShaders();
            shaderLoaderContext.AssertShader(type.GetNestedType("Folder")!, "Test1_vert_hlsl");
            shaderLoaderContext.AssertShader(type.GetNestedType("AddedShaders")!.GetNestedType($"{outputKind}_{beforeTarget}")!, "Test2_vert_hlsl");
        }

        project.BuildAndCheck(TaskExecutedWithNoCompile);
    }

    [TestMethod]
    [DataRow("csharp")]
    [DataRow("content")]
    public void SpecialCharactersInFileNames(string outputKind)
    {
        // The characters that are special for MSBuild, or not allowed in the name of a file generated by Roslyn
        const string shaderFile = "Test'%20;!Sub.vert.hlsl";
        const string includeFile = "part%20factor;'1.hlsl";
        var project = ProjectContext.Create($"SpecialCharacters_{outputKind}", $"<PropertyGroup><ShaderCompilerOption_output_kind>{outputKind}</ShaderCompilerOption_output_kind></PropertyGroup>");
        project.WriteAllText(shaderFile, ShaderHlslWithInclude1.Replace("include1.hlsl", includeFile));
        project.WriteAllText(includeFile, "#define DEFAULT_VALUE 3.0\n");

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        if (outputKind == "content")
        {
            Assert.IsTrue(File.Exists(Path.Combine(project.GetBinaryFolder(), $"{shaderFile}.spv")));
        }
        else
        {
            using var shaderLoaderContext = project.LoadAssembly();
            shaderLoaderContext.AssertShader(shaderLoaderContext.LoadCompiledShaders(), "Test_20_Sub_vert_hlsl");
        }

        // The first build doesn't know the includes yet
        project.BuildAndCheck(TaskExecutedWithNoCompile);

        project.WriteAllText(includeFile, "#define DEFAULT_VALUE 4.0\n");
        Assert.Contains("ShaderCompileTask", project.Build().Tasks);
        project.BuildAndCheck(TaskExecutedWithNoCompile);
    }

    [TestMethod]
    public void EncodedCharactersInFileNamesDoNotCollide()
    {
        var project = ProjectContext.Create("EncodedCharacters");
        project.WriteAllText("Test%Sub.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Test{0025}Sub.vert.hlsl", ShaderHlsl1);

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);

        using var shaderLoaderContext = project.LoadAssembly();
        var type = shaderLoaderContext.LoadCompiledShaders();
        shaderLoaderContext.AssertShader(type, "Test_Sub_vert_hlsl");
        shaderLoaderContext.AssertShader(type, "Test_0025_Sub_vert_hlsl");
    }

    [TestMethod]
    public void MarkerFileIsDeletedBeforeCompiling()
    {
        // Otherwise a build stopped while it compiles leaves outputs that the next build takes as complete
        const string markerFile = "ShaderCompiler_output.txt";
        var project = ProjectContext.Create("MarkerFile");
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1 + "// Changed\n");

        var events = new BlockingCollection<(WatcherChangeTypes Type, string Name)>();
        using var watcher = new FileSystemWatcher(Path.Combine(project.ProjectFolder, "obj")) { IncludeSubdirectories = true };
        FileSystemEventHandler handler = (_, e) => events.Add((e.ChangeType, Path.GetFileName(e.Name!)));
        watcher.Created += handler;
        watcher.Changed += handler;
        watcher.Deleted += handler;
        watcher.EnableRaisingEvents = true;
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);

        var isDeleted = false;
        while (events.TryTake(out var item, TimeSpan.FromSeconds(10)))
        {
            isDeleted |= item == (WatcherChangeTypes.Deleted, markerFile);
            if (item.Name == "Test.vert.hlsl.deps")
            {
                Assert.IsTrue(isDeleted, "The marker file still exists while the compiler writes its outputs");
                return;
            }
        }
        Assert.Fail("The compiler did not write its outputs");
    }

    [TestMethod]
    public void NewIncludeThatHidesAnotherIsCompiled()
    {
        var project = ProjectContext.Create("HiddenInclude", """<ItemGroup><ShaderCompilerGlobalOption_include_directory Include="include"/></ItemGroup>""");
        project.WriteAllText("Test.vert.hlsl", ShaderHlslWithInclude1);
        project.WriteAllText("include/include1.hlsl", "#define DEFAULT_VALUE 3.0\n");
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        project.BuildAndCheck(TaskExecutedWithNoCompile);

        project.WriteAllText("include1.hlsl", "#define DEFAULT_VALUE 4.0\n");

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        project.BuildAndCheck(TaskExecutedWithNoCompile);
    }

    [TestMethod]
    [DataRow("SameOutput", "Other/Test.vert.hlsl", "Test.vert.hlsl", "have the same output")]
    [DataRow("SameOutputNotCanonical", "Other/Test.vert.hlsl", "Folder\\..\\.\\Test.vert.hlsl", "have the same output")]
    [DataRow("SameSource", "Test.vert.hlsl", "Test.vert.hlsl", "is included several times")]
    public void SeveralShadersWithSameOutputAreReported(string projectName, string shaderFile, string link, string expectedError)
    {
        var project = ProjectContext.Create(projectName, $"""<ItemGroup><ShaderCompile Remove="Other/**"/><ShaderCompile Include="{shaderFile}" Link="{link}"/></ItemGroup>""");
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);
        project.WriteAllText(shaderFile, ShaderHlsl1);

        var result = project.Build();

        Assert.IsFalse(result.Success, "The build should have failed");
        Assert.Contains(expectedError, result.Output);
    }

    [TestMethod]
    public void GeometryShader()
    {
        var project = ProjectContext.Create("GeometryShader");
        project.WriteAllText("Test.geom", ShaderGeom1);

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);

        using var shaderLoaderContext = project.LoadAssembly();
        shaderLoaderContext.AssertShader(shaderLoaderContext.LoadCompiledShaders(), "Test_geom");
    }

    [TestMethod]
    public void ShaderStagePerItem()
    {
        var project = ProjectContext.Create("ShaderStagePerItem", """
            <ItemGroup>
              <ShaderCompile Include="Test.hlsl" ShaderCompilerOption_shader_stage="vertex"/>
            </ItemGroup>
            """);
        project.WriteAllText("Test.hlsl", ShaderWithoutStage);

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
    }

    [TestMethod]
    public void WarningsAreReportedAsBuildWarnings()
    {
        // The path is not in the code page of the console
        const string shaderFile = "シェーダー/Test.vert";
        var project = ProjectContext.Create("Warnings");
        project.WriteAllText(shaderFile, ShaderWithWarning);

        var result = project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        Assert.HasCount(1, result.Diagnostics, result.Output);
        Assert.Contains("Test.vert(2,1): warning: '#extension' : extension not supported: GL_NOT_THERE", result.Diagnostics[0]);
        Assert.Contains("warning XSC0001: ", result.Output);
        Assert.Contains($"{Path.Combine(project.ProjectFolder, shaderFile.Replace('/', Path.DirectorySeparatorChar))}(2,1", File.ReadAllText(project.LogFile));

        // An up-to-date shader doesn't show its warnings, also when another one is compiled
        result = project.BuildAndCheck(TaskExecutedWithNoCompile);
        Assert.IsEmpty(result.Diagnostics, result.Output);
        project.WriteAllText("Test2.vert.hlsl", ShaderHlsl1);
        result = project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        Assert.IsEmpty(result.Diagnostics, result.Output);
    }

    [TestMethod]
    public void WarningsFollowPropertiesOfWarnings()
    {
        var project = ProjectContext.Create("WarningsAsErrors");
        project.WriteAllText("Test.vert", ShaderWithWarning);

        // Building again is not enough to get rid of the error, and the code of another warning doesn't matter
        foreach (var otherCode in (string[])["", "XSC00010"])
        {
            var result = project.Build("-p:TreatWarningsAsErrors=true", $"-p:WarningsNotAsErrors={otherCode}");
            Assert.IsFalse(result.Success, "The build should have failed");
            Assert.HasCount(1, result.Diagnostics, result.Output);
            Assert.Contains("Test.vert(2,1): error: '#extension'", result.Diagnostics[0]);
            Assert.Contains("error XSC0001: ", result.Output);
        }

        var notAsErrors = project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile, "-p:TreatWarningsAsErrors=true", "-p:WarningsNotAsErrors=CS0168%3Bxsc0001");
        Assert.HasCount(1, notAsErrors.Diagnostics, notAsErrors.Output);
        Assert.Contains("warning XSC0001: ", notAsErrors.Output);

        // The shader is up-to-date, but its warnings are now errors
        Assert.IsFalse(project.Build("-p:WarningsAsErrors=XSC0001").Success);

        project.WriteAllText("Test.vert", ShaderWithWarning + "\n");
        var noWarn = project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile, "-p:TreatWarningsAsErrors=true", "-p:NoWarn=XSC0001");
        Assert.IsEmpty(noWarn.Diagnostics, noWarn.Output);
    }

    [TestMethod]
    public void FailureOfTheCompilerIsReportedOnce()
    {
        var project = ProjectContext.Create("CompilerFailure", """
            <Target Name="BreakBatchFile" BeforeTargets="ShaderCompile">
              <WriteLinesToFile File="$(_ShaderCompilerOutputBatchFile)" Lines="NOT_JSON" Overwrite="true"/>
            </Target>
            """);
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);

        var result = project.Build();

        Assert.IsFalse(result.Success, "The build should have failed");
        Assert.Contains("error : The shader compiler failed with the exit code", result.Output);

        // The log repeats the error in its summary, but the exception must not be a message as well
        var lines = File.ReadAllLines(project.LogFile).Where(line => line.Contains("Unhandled exception")).ToList();
        Assert.IsNotEmpty(lines);
        Assert.IsTrue(lines.All(line => line.Contains(": error : ")), string.Join(Environment.NewLine, lines));
    }

    [TestMethod]
    public void MissingStageIsReportedAsBuildError()
    {
        var project = ProjectContext.Create("MissingStage", """<ItemGroup><ShaderCompile Include="Test.hlsl"/></ItemGroup>""");
        project.WriteAllText("Test.hlsl", ShaderWithoutStage);

        var result = project.Build();

        Assert.IsFalse(result.Success, "The build should have failed");
        Assert.HasCount(1, result.Diagnostics, result.Output);
        Assert.Contains("Test.hlsl(1,1): error: Stage not specified", result.Diagnostics[0]);
    }

    [TestMethod]
    [DataRow("output_kind", ValidOptionValues.OutputKind)]
    [DataRow("source_language", ValidOptionValues.SourceLanguage)]
    [DataRow("target_env", ValidOptionValues.TargetEnv)]
    [DataRow("target_spv", ValidOptionValues.TargetSpv)]
    [DataRow("shader_stage", ValidOptionValues.ShaderStage)]
    [DataRow("compression", ValidOptionValues.Compression)]
    public void InvalidOptionIsReportedAsBuildError(string option, string validValues)
    {
        var project = ProjectContext.Create($"InvalidOption_{option}", $"""<ItemGroup><ShaderCompile Update="Test.vert.hlsl" ShaderCompilerOption_{option}="$(OptionOfShader)"/></ItemGroup>""");
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);
        var expected = $"error: Invalid value `invalid` of the option `ShaderCompilerOption_{option}`. Valid values are: {validValues}.";

        var result = project.Build($"-p:ShaderCompilerOption_{option}=invalid");

        Assert.IsFalse(result.Success, "The build should have failed");
        Assert.HasCount(1, result.Diagnostics, result.Output);
        Assert.Contains(expected, result.Diagnostics[0]);

        result = project.Build("-p:OptionOfShader=invalid");

        Assert.IsFalse(result.Success, "The build should have failed");
        Assert.HasCount(1, result.Diagnostics, result.Output);
        Assert.Contains($"Test.vert.hlsl(1,1): {expected}", result.Diagnostics[0]);
    }

    [TestMethod]
    public void OlderTargetFrameworks()
    {
        var project = ProjectContext.Create("OlderTargetFrameworks", """
            <PropertyGroup>
              <TargetFramework></TargetFramework>
              <TargetFrameworks>net8.0;netstandard2.0</TargetFrameworks>
              <Nullable>disable</Nullable>
              <ImplicitUsings>disable</ImplicitUsings>
            </PropertyGroup>
            """);
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);
        // Fails to compile if the shader is not accessible with the type expected for the target framework
        project.WriteAllText("Usage.cs", """
            public static class Usage
            {
            #if NET8_0
                public static System.ReadOnlySpan<byte> Shader => OlderTargetFrameworks.CompiledShaders.Test_vert_hlsl;
            #else
                public static byte[] Shader => OlderTargetFrameworks.CompiledShaders.Test_vert_hlsl;
            #endif
            }
            """);

        var result = project.Build();

        Assert.IsTrue(result.Success, result.Output);
        foreach (var targetFramework in new[] { "net8.0", "netstandard2.0" })
        {
            var csFile = Path.Combine(project.ProjectFolder, "obj", "Debug", targetFramework, "ShaderCompiler", "cs", "Test.vert.hlsl.cs");
            Assert.IsTrue(File.Exists(csFile), $"The file `{csFile}` was not found");
        }
    }

    [TestMethod]
    public void ArtifactsOutput()
    {
        var project = ProjectContext.Create("ArtifactsOutput");
        project.WriteAllText("Directory.Build.props", """
            <Project>
              <Import Project="../Directory.Build.props"/>
              <PropertyGroup>
                <ArtifactsPath>$(MSBuildThisFileDirectory)bin/artifacts</ArtifactsPath>
              </PropertyGroup>
            </Project>
            """);
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);

        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        var spvFile = Path.Combine(project.ProjectFolder, "bin", "artifacts", "obj", "ArtifactsOutput", "debug", "ShaderCompiler", "Test.vert.hlsl.spv");
        Assert.IsTrue(File.Exists(spvFile), $"The file `{spvFile}` was not found");

        project.BuildAndCheck(TaskExecutedWithNoCompile);
    }

    [TestMethod]
    [DataRow("spv", "Test.vert.hlsl.spv", true)]
    [DataRow("deps", "Test.vert.hlsl.deps", true)]
    [DataRow("cs", "cs/Test.vert.hlsl.cs", true)]
    [DataRow("tar", "MissingOutput_tar.CompiledShaders.tar", false)]
    public void MissingOutputIsGeneratedAgain(string name, string output, bool isCSharp)
    {
        var project = ProjectContext.Create($"MissingOutput_{name}", isCSharp ? "" : "<PropertyGroup><ShaderCompilerOption_output_kind>tar</ShaderCompilerOption_output_kind></PropertyGroup>");
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);

        var outputFile = Path.Combine(project.GetShaderCompilerIntermediateOutputFolder(), output);
        Assert.IsTrue(File.Exists(outputFile), $"The file `{outputFile}` was not found");
        File.Delete(outputFile);

        var result = project.Build();
        Assert.IsTrue(result.Success, result.Output);
        Assert.Contains("ShaderCompileTask", result.Tasks);
        Assert.IsTrue(File.Exists(outputFile), $"The file `{outputFile}` was not generated again");

        project.BuildAndCheck(TaskExecutedWithNoCompile);
    }

    [TestMethod]
    public void OnlyChangedShaderIsCompiledAgain()
    {
        var project = ProjectContext.Create("OnlyChangedShader");
        project.WriteAllText("Test1.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Test2.vert.hlsl", ShaderHlsl1);
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        var spvFile1 = Path.Combine(project.GetShaderCompilerIntermediateOutputFolder(), "Test1.vert.hlsl.spv");
        var spvFile2 = Path.Combine(project.GetShaderCompilerIntermediateOutputFolder(), "Test2.vert.hlsl.spv");
        var time1 = File.GetLastWriteTimeUtc(spvFile1);
        var time2 = File.GetLastWriteTimeUtc(spvFile2);

        project.WriteAllText("Test2.vert.hlsl", ShaderHlsl2);
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        Assert.AreEqual(time1, File.GetLastWriteTimeUtc(spvFile1));
        Assert.AreNotEqual(time2, File.GetLastWriteTimeUtc(spvFile2));

        // The options are inputs too
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile, "-p:ShaderCompilerOption_defines=NEW_DEFINE");
        Assert.AreNotEqual(time1, File.GetLastWriteTimeUtc(spvFile1));
        project.BuildAndCheck(TaskExecutedWithNoCompile, "-p:ShaderCompilerOption_defines=NEW_DEFINE");
    }

    [TestMethod]
    public void RemovedShaderIsRemovedFromTar()
    {
        var project = ProjectContext.Create("RemovedShader", "<PropertyGroup><ShaderCompilerOption_output_kind>tar</ShaderCompilerOption_output_kind></PropertyGroup>");
        project.WriteAllText("Test1.vert.hlsl", ShaderHlsl1);
        project.WriteAllText("Test2.vert.hlsl", ShaderHlsl1);
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);

        File.Delete(Path.Combine(project.ProjectFolder, "Test1.vert.hlsl"));
        var result = project.Build();

        Assert.IsTrue(result.Success, result.Output);
        using var reader = new TarReader(File.OpenRead(Path.Combine(project.GetBinaryFolder(), "RemovedShader.CompiledShaders.tar")));
        Assert.AreEqual("Test2.vert.hlsl.spv", reader.GetNextEntry()?.Name);
        Assert.IsNull(reader.GetNextEntry());
    }

    [TestMethod]
    [DataRow("csharp")]
    [DataRow("csharp", "true")]
    [DataRow("tar.gz")]
    [DataRow("content")]
    public void CleanDeletesOutputs(string outputKind, string compression = "")
    {
        var project = ProjectContext.Create($"Clean_{outputKind}{compression}", $"""
            <PropertyGroup>
              <ShaderCompilerOption_output_kind>{outputKind}</ShaderCompilerOption_output_kind>
              <ShaderCompilerOption_compression>{compression}</ShaderCompilerOption_compression>
            </PropertyGroup>
            """);
        project.WriteAllText("Test.vert.hlsl", ShaderHlsl1);
        project.BuildAndCheck(TaskExecutedWithShaderAndCSharpCompile);
        // The files to clean must also be tracked by a build that doesn't compile anything
        project.BuildAndCheck(TaskExecutedWithNoCompile);

        var result = project.Build("-t:Clean");

        Assert.IsTrue(result.Success, result.Output);
        var files = Directory.GetFiles(project.GetShaderCompilerIntermediateOutputFolder(), "*", SearchOption.AllDirectories);
        Assert.IsEmpty(files, string.Join(", ", files));
    }
}

// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.
using System;
using System.Globalization;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace XenoAtom.ShaderCompiler.SourceGen
{
    /// <summary>
    /// Source generator to include the SPIR-V binary as a C# file.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    internal class ShaderSourceGenerator : IIncrementalGenerator
    {
        public const string BuildMetadataSourceGenMetadata = $"build_metadata.AdditionalFiles." + nameof(ShaderCompilerConstants.ShaderCompile_SourceGenerator);
        public const string BuildMetadataSourceRelativeCSharpFile = $"build_metadata.AdditionalFiles." + nameof(ShaderCompilerConstants.ShaderCompile_RelativePathCSharp);
        public const string BuildMetadataSourceOutputKind = $"build_metadata.AdditionalFiles." + nameof(ShaderCompilerConstants.ShaderCompilerOption_output_kind);
        public const string BuildMetadataSourceCompression = $"build_metadata.AdditionalFiles." + nameof(ShaderCompilerConstants.ShaderCompilerOption_compression);
        public const string BuildPropertyCompression = "build_property." + nameof(ShaderCompilerConstants.ShaderCompilerOption_compression);
        public const string BuildPropertyShaderRootNamespace = "build_property." + nameof(ShaderCompilerConstants.ShaderCompilerGlobalOption_root_namespace);
        public const string BuildPropertyShaderClassName = "build_property." + nameof(ShaderCompilerConstants.ShaderCompilerGlobalOption_class_name);
        public const string BuildPropertyTestEmptySourceGenerator = "build_property." + nameof(ShaderCompilerConstants.ShaderCompilerGlobalOption_test_empty_source_generator);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var filesProvider = context.AdditionalTextsProvider.Combine(context.AnalyzerConfigOptionsProvider).Select(
                    ((AdditionalText, AnalyzerConfigOptionsProvider) tuple, CancellationToken cancellationToken) =>
                    {
                        var (additionalText, analyzerConfigOptions) = tuple;
                        var options = analyzerConfigOptions.GetOptions(additionalText);

                        if (!options.TryGetValue(BuildMetadataSourceOutputKind, out var outputKind) || !string.Equals(outputKind, "csharp", StringComparison.OrdinalIgnoreCase))
                        {
                            return default;
                        }

                        var (csNamespace, csClassName) = GetNames(analyzerConfigOptions.GlobalOptions);

                        if (options.TryGetValue(BuildMetadataSourceGenMetadata, out var sourceGenEnabled) &&
                            string.Equals(sourceGenEnabled, "true", StringComparison.OrdinalIgnoreCase) &&
                            options.TryGetValue(BuildMetadataSourceRelativeCSharpFile, out var csRelativeFilePath) && !string.IsNullOrEmpty(csRelativeFilePath))
                        {
                            SourceText? sourceText = null;
                            // Used for internal testing (case of Incremental Source Generator without a build to simulate the behavior in the IDE)
                            if (!analyzerConfigOptions.GlobalOptions.TryGetValue(BuildPropertyTestEmptySourceGenerator, out var testEmptySourceGen) ||
                                !string.Equals(testEmptySourceGen, "true", StringComparison.OrdinalIgnoreCase))
                            {
                                sourceText = additionalText.GetText(cancellationToken);
                            }
                            // We generate an empty file if the sourceText is null
                            // This happens when the IDE hasn't built anything, but we still want to generate a file with accessible properties for the shaders.
                            string text;
                            ShaderCompression compression;
                            if (sourceText != null)
                            {
                                // The options can be different from the ones that the file was generated with
                                text = sourceText.ToString();
                                compression = ShaderCompilerHelper.GetCompressionOfCSharpFile(text);
                            }
                            else
                            {
                                compression = GetCompression(options, analyzerConfigOptions.GlobalOptions);
                                text = ShaderCompilerHelper.GenerateCSharpFile(Array.Empty<byte>(), compression, 0, csRelativeFilePath, csNamespace, csClassName, null);
                            }

                            return (Path: csRelativeFilePath, Text: text, Compression: compression);
                        }

                        return default((string? Path, string? Text, ShaderCompression Compression));
                    })
                .WithTrackingName(ShaderCompilerConstants.ShaderCompilerTrackingName);


            context.RegisterSourceOutput(filesProvider, (spc, nameAndContent) =>
            {
                if (nameAndContent.Path != null && nameAndContent.Text != null)
                {
                    spc.AddSource(GetHintName(nameAndContent.Path), nameAndContent.Text);
                }
            });

            // The type shared by all compressed shaders only depends on the methods they use, not on their content
            var compressedShaderProvider = filesProvider.Select((file, _) => file.Compression).Collect()
                .Select((compressions, _) => (HasZstandard: compressions.Contains(ShaderCompression.Zstandard), HasGZip: compressions.Contains(ShaderCompression.GZip)))
                .Combine(context.AnalyzerConfigOptionsProvider.Select((options, _) => GetNames(options.GlobalOptions)));

            context.RegisterSourceOutput(compressedShaderProvider, (spc, source) =>
            {
                var ((hasZstandard, hasGZip), (csNamespace, csClassName)) = source;
                if (hasZstandard || hasGZip)
                {
                    // The name of a shader cannot have these braces, see GetHintName
                    spc.AddSource("{CompressedShader}.cs", ShaderCompilerHelper.GenerateCSharpCompressedShaderFile(csNamespace, csClassName, hasZstandard, hasGZip));
                }
            });
        }

        private static (string Namespace, string ClassName) GetNames(AnalyzerConfigOptions globalOptions)
        {
            if (!globalOptions.TryGetValue(BuildPropertyShaderRootNamespace, out var csNamespace) || string.IsNullOrEmpty(csNamespace))
            {
                csNamespace = "";
            }

            if (!globalOptions.TryGetValue(BuildPropertyShaderClassName, out var csClassName) || string.IsNullOrEmpty(csClassName))
            {
                csClassName = "CompiledShaders";
            }

            return (csNamespace, csClassName);
        }

        /// <summary>
        /// Gets the compression of a shader that is not compiled yet: its metadata, or else the property of the project. The build reports an invalid value.
        /// </summary>
        private static ShaderCompression GetCompression(AnalyzerConfigOptions options, AnalyzerConfigOptions globalOptions)
        {
            if (!options.TryGetValue(BuildMetadataSourceCompression, out var value) || string.IsNullOrEmpty(value))
            {
                globalOptions.TryGetValue(BuildPropertyCompression, out value);
            }

            return value != null && ShaderCompressionParser.TryParse(value, out var compression) ? compression : ShaderCompression.None;
        }

        /// <summary>
        /// Encodes the characters of a path that Roslyn doesn't allow in the name of a generated file, and the braces used by the encoding.
        /// </summary>
        private static string GetHintName(string path)
        {
            var builder = new StringBuilder(path.Length);
            foreach (var c in path)
            {
                if (char.IsLetterOrDigit(c) || ".,-+_ ()[]/\\".IndexOf(c) >= 0)
                {
                    builder.Append(c);
                }
                else
                {
                    builder.Append('{').Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append('}');
                }
            }

            return builder.ToString();
        }
    }
}

// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XenoAtom.ShaderCompiler.Tasks
{
    public class ShaderCompileTask : Task
    {
        [Required]
        public string? BatchFile { get; set; }

        [Required]
        public string? ShaderCompilerPath { get; set; }
        
        [Required]
        public string? ShaderCompilerOutputMarkerFile { get; set; }

        /// <summary>
        /// The path of the dotnet executable that runs the compiler. By default, the one running the build or the one found in the PATH.
        /// </summary>
        public string? DotNetHostPath { get; set; }

        public override bool Execute()
        {
            if (!File.Exists(ShaderCompilerPath))
            {
                Log.LogError($"ShaderCompilerPath does not exist: {ShaderCompilerPath}");
                return false;
            }

            var batchFile = BatchFile!;

            if (!File.Exists(batchFile))
            {
                Log.LogError($"BatchFile does not exist: {batchFile}");
                return false;
            }

            // The marker file only exists after a successful compilation: a build that fails or is stopped must compile again
            if (File.Exists(ShaderCompilerOutputMarkerFile))
            {
                File.Delete(ShaderCompilerOutputMarkerFile!);
            }

            var result = RunCompiler(batchFile);
            if (result)
            {
                File.WriteAllText(ShaderCompilerOutputMarkerFile!, "");
            }

            return result;
        }
        
        private bool RunCompiler(string batchFile)
        {
            try
            {
                var dotnetHostPath = DotNetHostPath;
                if (string.IsNullOrEmpty(dotnetHostPath))
                {
                    dotnetHostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
                }

                var processStartInfo = new ProcessStartInfo(string.IsNullOrEmpty(dotnetHostPath) ? "dotnet" : dotnetHostPath)
                {
                    Arguments = $"exec \"{ShaderCompilerPath}\" --batch \"{batchFile}\"",
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.CurrentDirectory // Path of the current project
                };

                processStartInfo.EnvironmentVariables[ShaderCompilerConstants.Utf8OutputEnvironmentVariable] = "1";

                // The lines that are not the error or the warning of a shader (e.g. an exception)
                var otherLines = new StringBuilder();

                using var process = new Process()
                {
                    EnableRaisingEvents = true,
                    StartInfo = processStartInfo
                };

                process.OutputDataReceived += (_, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data))
                    {
                        return;
                    }

                    Log.LogMessage(MessageImportance.High, e.Data);
                };

                process.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data))
                    {
                        return;
                    }

                    if (!TryLogErrorOrWarning(e.Data))
                    {
                        otherLines.AppendLine().Append(e.Data);
                    }
                };

                process.Start();

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                process.StandardInput.Dispose();

                process.WaitForExit();

                if (process.ExitCode != 0 && !Log.HasLoggedErrors)
                {
                    Log.LogError($"The shader compiler failed with the exit code {process.ExitCode}{otherLines}");
                }
                else if (otherLines.Length > 0)
                {
                    Log.LogMessage(MessageImportance.High, otherLines.ToString().TrimStart());
                }

                // MSBuild can turn a warning into an error
                return process.ExitCode == 0 && !Log.HasLoggedErrors;
            }
            catch (System.Exception ex)
            {
                Log.LogErrorFromException(ex);
                return false;
            }
        }

        private bool TryLogErrorOrWarning(string message)
        {
            var match = MatchWarningOrError.Match(message);
            if (match.Success)
            {
                var path = match.Groups["path"].Value;
                var line = match.Groups["line"].Value;
                var lineNumber = int.Parse(line);
                var columnNumber = match.Groups["column"].Success ? int.Parse(match.Groups["column"].Value) : 1;
                var kind = match.Groups["kind"].Value;
                var errorMessage = match.Groups["message"].Value;
                if (kind == "error")
                {
                    Log.LogError(null, null, null, path, lineNumber, columnNumber, lineNumber, columnNumber, errorMessage);
                }
                else
                {
                    Log.LogWarning(null, ShaderCompilerConstants.WarningCode, null, path, lineNumber, columnNumber, lineNumber, columnNumber, errorMessage);
                }
            }

            return match.Success;
        }

        private static readonly Regex MatchWarningOrError = new Regex(@"(?<path>.*?)\((?<line>\d+)(,(?<column>\d+))?\): (?<kind>error|warning): (?<message>.*)");
    }
}

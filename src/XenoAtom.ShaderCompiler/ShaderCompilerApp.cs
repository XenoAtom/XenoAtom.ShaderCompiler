// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace XenoAtom.ShaderCompiler;

/// <summary>
/// The main entry point for the shader compiler.
/// </summary>
public unsafe partial class ShaderCompilerApp : ShaderGlobalOptions, IDisposable
{
    private readonly Dictionary<string, DateTime> _includeFilesLastWriteTime = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Stack<ShaderCompilerContext> _contexts = new();
    private readonly List<(string RelativeSpvPath, string FullSpvPath, ShaderOutputKind OutputKind)> _processedFiles = new();
    private readonly HashSet<ShaderCompression> _compressionsOfCSharp = new();
    private readonly List<string> _batchIncludeDirectories = new();
    private volatile bool _hasOnlyPreprocessedFile;

    /// <summary>
    /// Gets or sets the current directory used to resolve relative paths.
    /// </summary>
    public string CurrentDirectory { get; set; } = Environment.CurrentDirectory;

    /// <summary>
    /// Gets or sets the batch file to use (optional).
    /// </summary>
    public string? BatchFile { get; set; }

    /// <summary>
    /// Gets or sets the output file (only used in single file mode).
    /// </summary>
    public string? OutputFile { get; set; }

    /// <summary>
    /// Gets or sets the IO function equivalent to <see cref="File.ReadAllText(string)"/>
    /// </summary>
    public Func<string, string> FileReadAllText { get; set; } = File.ReadAllText;

    /// <summary>
    /// Gets or sets the IO function equivalent to <see cref="File.Exists(string)"/>
    /// </summary>
    public Func<string, bool> FileExists { get; set; } = File.Exists;

    /// <summary>
    /// Gets or sets the IO function equivalent to <see cref="File.Create(string)"/>
    /// </summary>
    public Func<string, Stream> FileCreate { get; set; } = File.Create;

    /// <summary>
    /// Gets or sets the IO function equivalent to <see cref="File.Delete(string)"/>
    /// </summary>
    public Action<string> FileDelete { get; set; } = File.Delete;

    /// <summary>
    /// Gets or sets the IO function equivalent to <see cref="File.WriteAllBytes(string, byte[])"/>
    /// </summary>
    public Action<string, byte[]> FileWriteAllBytes { get; set; } = File.WriteAllBytes;

    /// <summary>
    /// Gets or sets the IO function equivalent to <see cref="File.GetLastWriteTimeUtc(string)"/>
    /// </summary>
    public Func<string, DateTime> FileGetLastWriteTimeUtc { get; set; } = File.GetLastWriteTimeUtc;

    /// <summary>
    /// Gets or sets the exception factory for the command line.
    /// </summary>
    public Func<string, Exception>  GetCommandException { get; set; } = message => new InvalidOperationException(message);

    /// <summary>
    /// Gets or sets the exception factory for the options of the command line.
    /// </summary>
    public Func<string, string, Exception> GetOptionException { get; set; } = (message, paramName) => new ArgumentException(message, paramName);

    /// <summary>
    /// Runs the shader compiler.
    /// </summary>
    /// <param name="output">The writer that receives the preprocessed text of the shaders, their errors and their warnings.</param>
    /// <returns>Zero for success; otherwise a non 0 value.</returns>
    public int Run(TextWriter output) => Run(output, output);

    /// <summary>
    /// Runs the shader compiler.
    /// </summary>
    /// <param name="output">The writer that receives the preprocessed text of the shaders.</param>
    /// <param name="error">The writer that receives the errors and the warnings of the shaders.</param>
    /// <returns>Zero for success; otherwise a non 0 value.</returns>
    public int Run(TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var inputFiles = InputFiles.ToList();
        _batchIncludeDirectories.Clear();
        _hasOnlyPreprocessedFile = false;

        var mergedOptionsBase = (ShaderFileOptions)this;
        if (BatchFile != null)
        {
            var batchFileContent = FileReadAllText(BatchFile);
            var batchOptionsJson = JsonSerializer.Deserialize(batchFileContent, JsonShaderGenerationContext.Default.JsonShaderGlobalOptions);
            if (batchOptionsJson == null)
            {
                throw GetCommandException($"Error: Unable to parse the batch file `{BatchFile}`");
            }
            ShaderGlobalOptions batchOptions;
            try
            {
                batchOptions = batchOptionsJson.ToRuntime();
            }
            catch (ArgumentException ex)
            {
                throw GetOptionException($"Error in the batch file `{BatchFile}`: {ex.Message}", "batch");
            }

            inputFiles.AddRange(batchOptions.InputFiles);

            CacheDirectory = batchOptions.CacheDirectory;
            MaxThreadCount = batchOptions.MaxThreadCount;
            CacheCSharpDirectory = batchOptions.CacheCSharpDirectory;
            _batchIncludeDirectories.AddRange(batchOptions.IncludeDirectories);
            GenerateDepsFile = batchOptions.GenerateDepsFile;
            Incremental = batchOptions.Incremental;
            WarningsAsErrors = batchOptions.WarningsAsErrors;
            RootNamespace = batchOptions.RootNamespace;
            ClassName = batchOptions.ClassName;
            ClassName = ClassName ?? "CompiledShaders";
            OutputKind = batchOptions.OutputKind;
            mergedOptionsBase = ShaderFileOptions.Merge(mergedOptionsBase, batchOptions);

            if (CacheDirectory == null)
            {
                throw GetCommandException("Error: Expecting a cache directory when using a batch file");
            }

            if (!Directory.Exists(CacheDirectory))
            {
                Directory.CreateDirectory(CacheDirectory);
            }
        }

        if (inputFiles.Count == 0)
        {
            throw GetCommandException("Error: Expecting an input file");
        }

        if (inputFiles.Count > 1 && OutputFile != null)
        {
            throw GetOptionException($"Error: Cannot use an output file with multiple input files. Input files = [{string.Join(", ", inputFiles)}]", "o");
        }
        
        int runResult = 0;
        try
        {
            if (MaxThreadCount == 1 || inputFiles.Count == 1)
            {
                var context = GetOrCreateCompilerContext();
                try
                {
                    foreach (var shaderFile in inputFiles)
                    {
                        try
                        {
                            // logic
                            if (!context.Run(shaderFile, output, error, mergedOptionsBase))
                            {
                                runResult = 1;
                            }
                        }
                        finally
                        {
                            context.Reset();
                        }
                    }
                }
                finally
                {
                    ReleaseCompilerContext(context);
                }
            }
            else
            {
                Parallel.ForEach(inputFiles, new ParallelOptions
                    {
                        MaxDegreeOfParallelism = MaxThreadCount is not > 0 ? Environment.ProcessorCount : MaxThreadCount.Value
                    },
                    shaderFile =>
                    {
                        var context = GetOrCreateCompilerContext();
                        try
                        {
                            // logic
                            if (!context.Run(shaderFile, output, error, mergedOptionsBase))
                            {
                                runResult = 1;
                            }
                        }
                        finally
                        {
                            ReleaseCompilerContext(context);
                        }
                    });
            }

            // An archive with a missing shader would look complete, so keep the previous one until all shaders compile
            if (runResult == 0 && (!ProcessTar(error) || !WriteCompressedShaderType(error)))
            {
                runResult = 1;
            }
        }
        finally
        {
            DisposeAllContexts();

            lock (_includeFilesLastWriteTime)
            {
                _includeFilesLastWriteTime.Clear();
            }

            lock (_processedFiles)
            {
                _processedFiles.Clear();
            }

            lock (_compressionsOfCSharp)
            {
                _compressionsOfCSharp.Clear();
            }
        }

        return runResult;
    }

    /// <summary>
    /// Writes the C# file with the type of the compressed shaders. The MSBuild integration doesn't use it: the source generator also has to work before any build.
    /// </summary>
    private bool WriteCompressedShaderType(TextWriter error)
    {
        if (_compressionsOfCSharp.Count == 0) return true;

        var csFile = Path.Combine(CacheCSharpDirectory!, "CompressedShader.cs");
        try
        {
            var text = ShaderCompilerHelper.GenerateCSharpCompressedShaderFile(RootNamespace ?? "", ClassName ?? "CompiledShaders", _compressionsOfCSharp.Contains(ShaderCompression.Zstandard), _compressionsOfCSharp.Contains(ShaderCompression.GZip));
            if (!FileExists(csFile) || FileReadAllText(csFile) != text)
            {
                FileWriteAllBytes(csFile, Encoding.UTF8.GetBytes(text));
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"{csFile}(1): error: Cannot write the type of the compressed shaders. {ex.Message}");
            return false;
        }
    }

    private bool ProcessTar(TextWriter error)
    {
        // Only supported in batch mode
        if (CacheDirectory is null) return true;

        // Collect all files to be included in the tar file
        var files = new List<(string RelativePath, string SourcePath)>();
        ShaderOutputKind? outputKind = null;
        lock (_processedFiles)
        {
            foreach (var processedFile in _processedFiles)
            {
                if (processedFile.OutputKind != ShaderOutputKind.Tar && processedFile.OutputKind != ShaderOutputKind.TarGz)
                {
                    continue;
                }

                files.Add((processedFile.RelativeSpvPath.Replace('\\', '/'), processedFile.FullSpvPath));

                outputKind ??= processedFile.OutputKind;
                if (outputKind != processedFile.OutputKind)
                {
                    throw GetCommandException("Error: Cannot mix tar and tar.gz files");
                }
            }
        }

        // Nothing was compiled because the shaders were only preprocessed: this says nothing about the archive of a previous run
        if (files.Count == 0 && _hasOnlyPreprocessedFile)
        {
            return true;
        }

        var tarFile = Path.Combine(CacheDirectory, $"{(string.IsNullOrEmpty(RootNamespace) ? "" : $"{RootNamespace}.")}{ClassName}.tar");
        var tarGzFile = $"{tarFile}.gz";

        if (files.Count > 0)
        {
            var archiveFile = outputKind == ShaderOutputKind.TarGz ? tarGzFile : tarFile;
            try
            {
                WriteArchive(archiveFile, outputKind == ShaderOutputKind.TarGz, files);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error.WriteLine($"{archiveFile}(1): error: Cannot write the archive. {ex.Message}");
                return false;
            }
        }

        // Delete the archive of a previous run that is not generated anymore
        return (outputKind == ShaderOutputKind.Tar || DeleteArchive(tarFile, error)) &&
               (outputKind == ShaderOutputKind.TarGz || DeleteArchive(tarGzFile, error));
    }

    private bool DeleteArchive(string archiveFile, TextWriter error)
    {
        try
        {
            if (FileExists(archiveFile))
            {
                FileDelete(archiveFile);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"{archiveFile}(1): error: Cannot delete the archive. {ex.Message}");
            return false;
        }
    }

    private void WriteArchive(string outputFile, bool isCompressed, List<(string RelativePath, string SourcePath)> files)
    {
        files.Sort((a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));

        var archive = new MemoryStream();
        if (isCompressed)
        {
            using var gzipStream = new GZipStream(archive, CompressionLevel.Optimal, true);
            WriteTar(gzipStream, files);
        }
        else
        {
            WriteTar(archive, files);
        }

        // The same files give the same archive, so this comparison detects any change: a shader added, removed or compiled, or an archive not entirely written
        var content = archive.GetBuffer().AsSpan(0, (int)archive.Length);
        if (FileExists(outputFile) && content.SequenceEqual(File.ReadAllBytes(outputFile)))
        {
            return;
        }

        using var outputStream = FileCreate(outputFile);
        outputStream.Write(content);
    }

    private void WriteTar(Stream stream, List<(string RelativePath, string SourcePath)> files)
    {
        // Contrary to Pax, the headers of the format Gnu don't contain the id of the process, which would make the archive different at each run
        using var tarWriter = new TarWriter(stream, TarEntryFormat.Gnu, true);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (relativePath, sourcePath) in files)
        {
            // Create an entry for each parent directory
            for (var i = relativePath.IndexOf('/'); i >= 0; i = relativePath.IndexOf('/', i + 1))
            {
                var directory = relativePath[..(i + 1)];
                if (directories.Add(directory))
                {
                    tarWriter.WriteEntry(new GnuTarEntry(TarEntryType.Directory, directory) { ModificationTime = DateTimeOffset.UnixEpoch });
                }
            }

            using var fileStream = File.OpenRead(sourcePath);
            tarWriter.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, relativePath)
            {
                DataStream = fileStream,
                ModificationTime = FileGetLastWriteTimeUtc(sourcePath)
            });
        }
    }

    /// <summary>
    /// Gets the include directories of this instance and of the current batch file.
    /// </summary>
    internal IEnumerable<string> GetAllIncludeDirectories() => IncludeDirectories.Concat(_batchIncludeDirectories);

    /// <summary>
    /// Notifies that a file was only preprocessed, without any output for an archive.
    /// </summary>
    internal void NotifyOnlyPreprocessedFile() => _hasOnlyPreprocessedFile = true;

    internal ShaderCompilerContext GetOrCreateCompilerContext()
    {
        lock(_contexts)
        {
            if (_contexts.Count == 0)
            {
                _contexts.Push(new ShaderCompilerContext(this));
            }

            return _contexts.Pop();
        }
    }

    internal void ReleaseCompilerContext(ShaderCompilerContext context)
    {
        context.Reset();
        lock(_contexts)
        {
            _contexts.Push(context);
        }
    }

    internal void AddProcessedFile(string relativeOutputSpv, string outputSpv, ShaderOutputKind outputKind)
    {
        lock (_processedFiles)
        {
            _processedFiles.Add((relativeOutputSpv, outputSpv, outputKind));
        }
    }

    /// <summary>
    /// Notifies that a C# file contains a shader with this compression.
    /// </summary>
    internal void AddCompressionOfCSharp(ShaderCompression compression)
    {
        if (compression == ShaderCompression.None) return;

        lock (_compressionsOfCSharp)
        {
            _compressionsOfCSharp.Add(compression);
        }
    }

    private void DisposeAllContexts()
    {
        lock(_contexts)
        {
            while (_contexts.Count > 0)
            {
                _contexts.Pop().Dispose();
            }
        }
    }
    
    internal DateTime GetCachedLastWriteTimeUtc(string path)
    {
        lock (_includeFilesLastWriteTime)
        {
            if (_includeFilesLastWriteTime.TryGetValue(path, out var lastWriteTime))
            {
                return lastWriteTime;
            }

            lastWriteTime = FileGetLastWriteTimeUtc(path);
            _includeFilesLastWriteTime[path] = lastWriteTime;
            return lastWriteTime;
        }
    }

    /// <summary>
    /// Releases the native compilers used by this instance.
    /// </summary>
    public void Dispose()
    {
        DisposeAllContexts();
    }
}
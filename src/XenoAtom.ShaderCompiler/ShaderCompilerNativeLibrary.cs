// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.InteropServices;
using XenoAtom.Interop;

namespace XenoAtom.ShaderCompiler;

/// <summary>
/// Loads the native library shaderc of the package XenoAtom.ShaderCompiler.Native from the folder <c>runtimes</c> next to the application.
/// </summary>
/// <remarks>
/// The .NET host finds the library by itself when it comes from the NuGet package. It doesn't when it comes from a project reference,
/// as in the tool dotnet-shaderc and in the package XenoAtom.ShaderCompiler.Build.
/// </remarks>
internal static class ShaderCompilerNativeLibrary
{
    /// <summary>
    /// Registers the resolver, unless the application has its own.
    /// </summary>
    public static void Register() => libshaderc.LibshadercDllImporterResolver ??= static (_, _, _) =>
    {
        // Returning zero falls back to the default search
        NativeLibrary.TryLoad(GetPath(AppContext.BaseDirectory), out var handle);
        return handle;
    };

    internal static string GetPath(string baseDirectory)
    {
        var (os, fileName) = OperatingSystem.IsWindows() ? ("win", "shaderc_shared.dll")
            : OperatingSystem.IsMacOS() ? ("osx", "libshaderc_shared.dylib")
            : (IsMusl() ? "linux-musl" : "linux", "libshaderc_shared.so");

        var architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        return Path.Combine(baseDirectory, "runtimes", $"{os}-{architecture}", "native", fileName);
    }

    // The runtime built by Microsoft has the identifier linux-musl-x64, the one built by Alpine alpine.3.22-x64
    private static bool IsMusl() => RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal)
                                    || RuntimeInformation.RuntimeIdentifier.StartsWith("alpine", StringComparison.Ordinal);
}

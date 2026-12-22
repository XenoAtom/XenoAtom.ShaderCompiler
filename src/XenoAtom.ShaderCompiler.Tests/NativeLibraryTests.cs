// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Security.Cryptography;

namespace XenoAtom.ShaderCompiler.Tests;

[TestClass]
public class NativeLibraryTests
{
    [TestMethod]
    public void LibrariesAreTheOnesBuiltByTheWorkflow()
    {
        var baseDirectory = AppContext.BaseDirectory;
        var expected = File.ReadAllLines(Path.Combine(baseDirectory, "SHA256SUMS"));

        // The format of sha256sum: the hash, two spaces and the path
        var actual = Directory.GetFiles(Path.Combine(baseDirectory, "runtimes"), "*shaderc_shared*", SearchOption.AllDirectories)
            .Select(file => $"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)))}  {Path.GetRelativePath(baseDirectory, file).Replace('\\', '/')}");

        Assert.HasCount(10, expected);
        CollectionAssert.AreEquivalent(expected, actual.ToArray());
    }
}

# XenoAtom.ShaderCompiler.Native

This package provides the native library [shaderc](https://github.com/google/shaderc) v2026.5 used by [XenoAtom.ShaderCompiler](https://github.com/XenoAtom/XenoAtom.ShaderCompiler). You don't need to reference it: `XenoAtom.ShaderCompiler` depends on it.

| Platforms | Requires |
|-----------|----------|
| `win-x64`, `win-x86`, `win-arm64` | |
| `linux-x64`, `linux-arm64` | glibc 2.28 |
| `linux-arm` | glibc 2.35 |
| `linux-musl-x64`, `linux-musl-arm64` | musl 1.2.3 |
| `osx-x64`, `osx-arm64` | macOS 13 |

The libraries are built from the official sources by a [GitHub workflow](https://github.com/XenoAtom/XenoAtom.ShaderCompiler/blob/main/.github/workflows/native.yml). `SHA256SUMS` has their hashes, and `THIRD-PARTY-NOTICES.txt` the licenses of shaderc, glslang, SPIRV-Tools and SPIRV-Headers.

# Native library shaderc

This folder builds the shared library of [shaderc](https://github.com/google/shaderc) that `XenoAtom.ShaderCompiler` uses, from the official sources of shaderc, glslang, SPIRV-Tools and SPIRV-Headers. Their commits and the hashes of their archives are pinned in [CMakeLists.txt](CMakeLists.txt).

| Platforms | Built with | Requires |
|-----------|------------|----------|
| `win-x64`, `win-x86`, `win-arm64` | Visual Studio 2022, static runtime | |
| `linux-x64`, `linux-arm64` | container manylinux_2_28 | glibc 2.28 |
| `linux-arm` | container Ubuntu 22.04, cross-compiled | glibc 2.35 |
| `linux-musl-x64`, `linux-musl-arm64` | container Alpine 3.17 | musl 1.2.3 |
| `osx-x64`, `osx-arm64` | Xcode | macOS 13 |

## Build

The workflow [native.yml](../.github/workflows/native.yml) builds all platforms when this folder changes, runs [smoke_test.c](smoke_test.c) on each of them and gathers the files in the artifact `shaderc-native`.

To build one platform on your machine, with CMake and Python 3:

```sh
./build.ps1 win-x64    # Windows, with Visual Studio
./build.sh linux-x64   # Linux, with Docker
./build.sh osx-arm64   # macOS, with Xcode
```

The result is in `build/package`.

## Update shaderc

1. In `CMakeLists.txt`, set the commit of the new version of shaderc and the commits of the file `DEPS` of this version, with the SHA-256 of their archives.
2. Push the change to a branch, and wait for the workflow `native`.
3. Replace the files of `src/XenoAtom.ShaderCompiler.Native` by the ones of its artifact:

   ```sh
   gh run download <run id> --name shaderc-native --dir src/XenoAtom.ShaderCompiler.Native
   ```
4. Run the tests: the workflow `ci` runs them on all platforms except `win-x86`, `linux-arm` and `osx-arm64`, which only have the smoke test.

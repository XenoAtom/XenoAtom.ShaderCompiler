#!/bin/sh
# Builds shaderc for Linux (in a container, with Docker) or macOS: ./build.sh <runtime identifier>
set -e
cd "$(dirname "$0")"
rid=$1
options=""

platform=linux/amd64
case "$rid" in *-arm64) platform=linux/arm64 ;; esac

# The images define the oldest version of the C library that can load the result
case "$rid" in
  linux-x64)        image=quay.io/pypa/manylinux_2_28_x86_64@sha256:70ef1f19865cfe172f19bc340a8937d119f29a00822803ae3f1880a6e5ae4de7 ;;
  linux-arm64)      image=quay.io/pypa/manylinux_2_28_aarch64@sha256:1f465d74b21124b939ef162897c89b92d97d287e3e82480618edd5a9ae5126a6 ;;
  linux-arm)        image=ubuntu:22.04@sha256:f8094bc50f643efc04935a4bc01e4050c7e117cfaefc6653c8215aa876f7762f ;;
  linux-musl-x64 | linux-musl-arm64) image=alpine:3.17@sha256:8fc3dacfb6d69da8d44e42390de777e48577085db99aa4e4af35f483eb08b989 ;;
  osx-x64)          options="-DCMAKE_OSX_ARCHITECTURES=x86_64 -DCMAKE_OSX_DEPLOYMENT_TARGET=13.0" ;;
  osx-arm64)        options="-DCMAKE_OSX_ARCHITECTURES=arm64 -DCMAKE_OSX_DEPLOYMENT_TARGET=13.0" ;;
  *) echo "Usage: $0 linux-x64|linux-arm64|linux-arm|linux-musl-x64|linux-musl-arm64|osx-x64|osx-arm64" >&2; exit 1 ;;
esac

if [ -n "$image" ] && [ -z "$SHADERC_IN_CONTAINER" ]; then
  exec docker run --rm --platform "$platform" -e SHADERC_IN_CONTAINER=1 -v "$PWD:/ext" "$image" sh /ext/build.sh "$rid"
fi

case "$rid" in
  linux-musl-*) apk add --no-cache g++ make cmake python3 ;;
  linux-arm)
    apt-get update
    apt-get install -y --no-install-recommends ca-certificates g++ g++-arm-linux-gnueabihf make cmake python3 qemu-user
    options="-DCMAKE_SYSTEM_NAME=Linux -DCMAKE_SYSTEM_PROCESSOR=arm -DCMAKE_C_COMPILER=arm-linux-gnueabihf-gcc -DCMAKE_CXX_COMPILER=arm-linux-gnueabihf-g++ -DCMAKE_CROSSCOMPILING_EMULATOR=qemu-arm;-L;/usr/arm-linux-gnueabihf"
    ;;
  linux-*) PATH="$PATH:/opt/python/cp312-cp312/bin" ;;
esac

# shellcheck disable=SC2086 # the options don't contain any space
cmake -S . -B "build/$rid" -DCMAKE_BUILD_TYPE=Release "-DSHADERC_RID=$rid" $options
cmake --build "build/$rid" --target package smoke_test --parallel "$(getconf _NPROCESSORS_ONLN)"
ctest --test-dir "build/$rid" --output-on-failure

# Builds the shared library of shaderc from its official sources. See readme.md.
cmake_minimum_required(VERSION 3.22.1)
project(xenoatom_shaderc C CXX)

set(SHADERC_RID "" CACHE STRING "The .NET runtime identifier of the library (e.g. linux-x64)")
if(NOT SHADERC_RID)
  message(FATAL_ERROR "SHADERC_RID is required")
endif()

# shaderc v2026.5, with the dependencies pinned by its file DEPS. To update: change the commits and the hashes of the archives.
include(FetchContent)
function(declare_source name repository commit sha256)
  FetchContent_Declare(${name}
    URL https://github.com/${repository}/archive/${commit}.tar.gz
    URL_HASH SHA256=${sha256}
    ${ARGN})
endfunction()

# The folder given by SOURCE_SUBDIR doesn't exist: the dependencies are only downloaded, shaderc adds them to the build
declare_source(glslang KhronosGroup/glslang d1af4663be4afac702c852479b233a93272165b9 74806a9792383a064bff66be49fa205aaef241a13b4fb517ccb3a41b0a089413 SOURCE_SUBDIR _none)
declare_source(spirv_headers KhronosGroup/SPIRV-Headers fb1379425b16e58dcbdda7be0f8604a7f5cdce78 392a1bdee677e72186fa1bebca50231bc66a3c266ea3288a8aec5f2ff61e0074 SOURCE_SUBDIR _none)
declare_source(spirv_tools KhronosGroup/SPIRV-Tools bae21b0eccf2959ae63addd37723403a30eb1070 a8dc95612d2d8f75b3b5a71030043f3bfb72e5038c446d6ca49a997b50482521 SOURCE_SUBDIR _none)
declare_source(shaderc google/shaderc a990be083b48bd2357fe0c2db553ca92ac125494 bd9da3e86f6b36d3ad38daf8571066324fb424e112bf24de137617b0688992cd)
FetchContent_MakeAvailable(glslang spirv_headers spirv_tools)

set(SHADERC_GLSLANG_DIR "${glslang_SOURCE_DIR}" CACHE STRING "" FORCE)
set(SHADERC_SPIRV_HEADERS_DIR "${spirv_headers_SOURCE_DIR}" CACHE STRING "" FORCE)
set(SHADERC_SPIRV_TOOLS_DIR "${spirv_tools_SOURCE_DIR}" CACHE STRING "" FORCE)
foreach(option SHADERC_SKIP_TESTS SHADERC_SKIP_EXAMPLES SHADERC_SKIP_EXECUTABLES SHADERC_SKIP_COPYRIGHT_CHECK SHADERC_ENABLE_HLSL)
  set(${option} ON CACHE BOOL "" FORCE)
endforeach()
set(SHADERC_ENABLE_WERROR_COMPILE OFF CACHE BOOL "" FORCE)

# The library only depends on the libraries of the system: the runtime of C++ is linked statically, except on macOS where it is part of the system
set(CMAKE_MSVC_RUNTIME_LIBRARY MultiThreaded)
if(NOT MSVC)
  add_compile_options(-ffunction-sections -fdata-sections)
endif()
FetchContent_MakeAvailable(shaderc)

# Only export the functions of shaderc
if(APPLE)
  target_link_options(shaderc_shared PRIVATE -Wl,-dead_strip -Wl,-x "-Wl,-exported_symbol,_shaderc_*")
elseif(UNIX)
  target_link_options(shaderc_shared PRIVATE -static-libstdc++ -static-libgcc -Wl,--gc-sections -s "-Wl,--version-script=${CMAKE_CURRENT_SOURCE_DIR}/shaderc.map")
endif()

# Copy the library to the layout of a NuGet package, without the version in its name
set(package_dir "${CMAKE_CURRENT_SOURCE_DIR}/build/package")
if(WIN32)
  set(package_file "$<TARGET_FILE_NAME:shaderc_shared>")
else()
  set(package_file "$<TARGET_LINKER_FILE_NAME:shaderc_shared>")
endif()
add_custom_target(package ALL
  COMMAND ${CMAKE_COMMAND} -E make_directory "${package_dir}/runtimes/${SHADERC_RID}/native"
  COMMAND ${CMAKE_COMMAND} -E copy "$<TARGET_FILE:shaderc_shared>" "${package_dir}/runtimes/${SHADERC_RID}/native/${package_file}"
  DEPENDS shaderc_shared)

file(WRITE "${package_dir}/THIRD-PARTY-NOTICES.txt" "The native library shaderc_shared contains the following projects.\n")
function(add_notice name url license_file)
  file(READ "${license_file}" license)
  string(REPEAT "=" 80 separator)
  file(APPEND "${package_dir}/THIRD-PARTY-NOTICES.txt" "\n${separator}\n${name} - ${url}\n${separator}\n\n${license}")
endfunction()
add_notice(shaderc https://github.com/google/shaderc "${shaderc_SOURCE_DIR}/LICENSE")
add_notice(glslang https://github.com/KhronosGroup/glslang "${glslang_SOURCE_DIR}/LICENSE.txt")
add_notice(SPIRV-Tools https://github.com/KhronosGroup/SPIRV-Tools "${spirv_tools_SOURCE_DIR}/LICENSE")
add_notice(SPIRV-Headers https://github.com/KhronosGroup/SPIRV-Headers "${spirv_headers_SOURCE_DIR}/LICENSE")

enable_testing()
add_executable(smoke_test smoke_test.c)
target_link_libraries(smoke_test PRIVATE shaderc_shared)
if(WIN32)
  # Windows searches the folder of the executable first: without this copy, it could load another shaderc found in PATH
  add_custom_command(TARGET smoke_test POST_BUILD
    COMMAND ${CMAKE_COMMAND} -E copy "$<TARGET_FILE:shaderc_shared>" "$<TARGET_FILE_DIR:smoke_test>")
endif()
add_test(NAME smoke_test COMMAND smoke_test)
set_tests_properties(smoke_test PROPERTIES TIMEOUT 60)

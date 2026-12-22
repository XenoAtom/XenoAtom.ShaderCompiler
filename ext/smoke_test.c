// Checks that the library loads on this platform and compiles GLSL and HLSL for Vulkan 1.4 (SPIR-V 1.6).
#include <shaderc/shaderc.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

static int compile(shaderc_compiler_t compiler, const char* name, shaderc_source_language language, const char* source, int expect_success)
{
    shaderc_compile_options_t options = shaderc_compile_options_initialize();
    shaderc_compile_options_set_source_language(options, language);
    shaderc_compile_options_set_target_env(options, shaderc_target_env_vulkan, shaderc_env_version_vulkan_1_4);
    shaderc_compile_options_set_optimization_level(options, shaderc_optimization_level_performance);

    shaderc_compilation_result_t result = shaderc_compile_into_spv(compiler, source, strlen(source), shaderc_vertex_shader, name, "main", options);
    int success = shaderc_result_get_compilation_status(result) == shaderc_compilation_status_success;
    int passed = success == expect_success;
    if (success)
    {
        const uint32_t* words = (const uint32_t*)shaderc_result_get_bytes(result);
        passed &= shaderc_result_get_length(result) > 20 && words[0] == 0x07230203 && words[1] == 0x00010600;
    }

    printf("%s: %s %s\n", passed ? "ok" : "FAILED", name, shaderc_result_get_error_message(result));
    shaderc_result_release(result);
    shaderc_compile_options_release(options);
    return passed;
}

int main(void)
{
    shaderc_compiler_t compiler = shaderc_compiler_initialize();
    int passed = compile(compiler, "glsl.vert", shaderc_source_language_glsl, "#version 460\nvoid main() { gl_Position = vec4(1.0); }\n", 1);
    passed &= compile(compiler, "hlsl.vert", shaderc_source_language_hlsl, "float4 main(float2 p : POSITION) : SV_POSITION { return float4(p, 0, 1); }\n", 1);
    passed &= compile(compiler, "invalid.vert", shaderc_source_language_glsl, "#version 460\nvoid main() { undefined; }\n", 0);
    shaderc_compiler_release(compiler);
    return passed ? 0 : 1;
}

# Builds shaderc for Windows, with Visual Studio 2022 or later: ./build.ps1 <runtime identifier>
param(
    [Parameter(Mandatory)][ValidateSet('win-x64', 'win-x86', 'win-arm64')][string]$Rid,
    # The smoke test cannot run when the machine doesn't support the architecture
    [switch]$SkipTest
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$architecture = @{ 'win-x64' = 'x64'; 'win-x86' = 'Win32'; 'win-arm64' = 'ARM64' }[$Rid]
$buildFolder = "$PSScriptRoot/build/$Rid"
cmake -S $PSScriptRoot -B $buildFolder -A $architecture "-DSHADERC_RID=$Rid"
cmake --build $buildFolder --config Release --target package smoke_test --parallel
if (-not $SkipTest) {
    ctest --test-dir $buildFolder -C Release --output-on-failure
}

param(
    [ValidateSet('Debug', 'Release')]
    [string]$Config = 'Release',
    [string]$ToolchainDir = '',
    [int]$Jobs = 0,
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$buildDir = Join-Path $root 'build'
$cacheFile = Join-Path $buildDir 'CMakeCache.txt'

if ($Clean -and (Test-Path $buildDir)) {
    Remove-Item $buildDir -Recurse -Force
}

$cmakeArgs = @(
    '-S', $root,
    '-B', $buildDir,
    '-G', 'Ninja',
    "-DCMAKE_BUILD_TYPE=$Config"
)

# Toolchain options are needed only on the first configure.
# Use -Clean to switch the toolchain or build directory.
if (-not (Test-Path $cacheFile)) {
    $cmakeArgs += "-DCMAKE_TOOLCHAIN_FILE=$root/cmake/arm-none-eabi.cmake"
    if ($ToolchainDir) {
        $cmakeArgs += "-DTOOLCHAIN_DIR=$ToolchainDir"
    }
}

& cmake @cmakeArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$buildArgs = @('--build', $buildDir)
if ($Jobs -gt 0) {
    $buildArgs += @('--parallel', $Jobs)
} else {
    $buildArgs += '--parallel'
}

& cmake @buildArgs
exit $LASTEXITCODE

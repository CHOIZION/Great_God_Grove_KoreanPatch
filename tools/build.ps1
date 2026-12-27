param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Great God Grove",
    [switch]$Deploy
)

$ErrorActionPreference = "Stop"

$RepoRoot   = Split-Path -Parent $PSScriptRoot
$ManagedDir = Join-Path $GameDir "Great God Grove_Data\Managed"
$BepCoreDir = Join-Path $GameDir "BepInEx\core"
$PluginDir  = Join-Path $GameDir "BepInEx\plugins\GreatGodGroveKorean"
$TransDir   = Join-Path $PluginDir "translations"
$DistDir    = Join-Path $RepoRoot "dist"
$SrcFile    = Join-Path $RepoRoot "src\GreatGodGroveKoreanPlugin.cs"
$TransFile  = Join-Path $RepoRoot "translations\korean_patch.json"
$OutDll     = Join-Path $DistDir "GreatGodGroveKorean.dll"
$Csc        = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $Csc)) { throw "C# compiler not found: $Csc" }
if (-not (Test-Path $ManagedDir)) { throw "Game Managed directory not found: $ManagedDir (use -GameDir to specify path)" }
if (-not (Test-Path $BepCoreDir)) { throw "BepInEx/core not found: $BepCoreDir (install BepInEx 5 x64 first)" }

New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

$refs = @(
    (Join-Path $ManagedDir "mscorlib.dll"),
    (Join-Path $ManagedDir "netstandard.dll"),
    (Join-Path $ManagedDir "System.dll"),
    (Join-Path $ManagedDir "System.Core.dll"),
    (Join-Path $ManagedDir "Assembly-CSharp.dll"),
    (Join-Path $ManagedDir "UnityEngine.dll"),
    (Join-Path $ManagedDir "UnityEngine.CoreModule.dll"),
    (Join-Path $ManagedDir "UnityEngine.UI.dll"),
    (Join-Path $ManagedDir "UnityEngine.TextRenderingModule.dll"),
    (Join-Path $ManagedDir "UnityEngine.TextCoreFontEngineModule.dll"),
    (Join-Path $ManagedDir "UnityEngine.TextCoreTextEngineModule.dll"),
    (Join-Path $ManagedDir "Unity.TextMeshPro.dll"),
    (Join-Path $BepCoreDir "BepInEx.dll"),
    (Join-Path $BepCoreDir "0Harmony.dll")
)

$cscArgs = @("/nologo", "/target:library", "/optimize+", "/nostdlib+", "/noconfig", "/utf8output", "/out:$OutDll")
foreach ($r in $refs) {
    if (-not (Test-Path $r)) { throw "Missing reference DLL: $r" }
    $cscArgs += "/r:$r"
}
$cscArgs += $SrcFile

Write-Host "Compiling GreatGodGroveKorean.dll..."
& $Csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Compilation failed!" }
Write-Host "Build succeeded: $OutDll"

if ($Deploy) {
    New-Item -ItemType Directory -Force -Path $TransDir | Out-Null
    Copy-Item -Path $OutDll -Destination (Join-Path $PluginDir "GreatGodGroveKorean.dll") -Force
    if (Test-Path $TransFile) {
        Copy-Item -Path $TransFile -Destination (Join-Path $TransDir "korean_patch.json") -Force
    }
    Write-Host "Deployed to: $PluginDir"
}

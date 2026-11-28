<#
.SYNOPSIS
    Builds ShipbreakerCoop.dll with the .NET SDK's C# compiler and packs the player zip
    (BepInEx 5 mod loader + the mod), ready to attach to a GitHub release.

.DESCRIPTION
    Runs on Windows PowerShell 5.1 or later; needs the .NET SDK (dotnet) and the game installed.

    The mod loader, licenses and player guide are taken unchanged from the upstream v0.5.2 player zip,
    which is downloaded once into bin/ and only used if its SHA-256 matches the value pinned below.
    The mod DLL in it is replaced by the one built here, and changelog.txt by this repository's CHANGELOG.md.

    Rail contract
      Base zip   Used only when its SHA-256 equals $BaseZipSha256; anything else stops the build.
      Output     dist/ShipbreakerCoop_v<version>.zip, entries with forward slashes, winhttp.dll written last
                 (the mod loader only switches on once every other file is in place).
      Version    Read from src/Plugin.cs; never typed twice.
      Not built  The astronaut model (assets/Avatar.bin) is not public, so other players show as simple figures.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\release.ps1
    powershell -ExecutionPolicy Bypass -File tools\release.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Hardspace Shipbreaker"
#>
param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Hardspace Shipbreaker",
    [string]$BaseZip = ""
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$BaseZipUrl = 'https://github.com/ScoutMaester/ShipbreakerCoop/releases/download/v0.5.2/ShipbreakerCoop_v0.5.2.zip'
$BaseZipSha256 = '13dd11b88b2f6082af005624ab3d57ef8684b1b58836487338afa495f5e26b2b'
$PluginEntry = 'BepInEx/plugins/ShipbreakerCoop/ShipbreakerCoop.dll'

$repo = Split-Path $PSScriptRoot -Parent
$bin = Join-Path $repo 'bin'
$dist = Join-Path $repo 'dist'
$managed = Join-Path $GameDir 'Shipbreaker_Data\Managed'
if (-not (Test-Path -LiteralPath (Join-Path $managed 'BBI.Unity.Game.dll'))) { throw "Game assemblies not found under $managed. Set -GameDir to your Hardspace: Shipbreaker folder." }
$version = [regex]::Match([IO.File]::ReadAllText((Join-Path $repo 'src\Plugin.cs')), 'const string Version = "([0-9.]+)"').Groups[1].Value
if (-not $version) { throw 'Could not read the version from src/Plugin.cs.' }
New-Item -ItemType Directory -Force -Path $bin, $dist | Out-Null

# --- base zip: mod loader, licenses, player guide --------------------------------------------------------
if (-not $BaseZip) {
    $BaseZip = Join-Path $bin 'base-v0.5.2.zip'
    if (-not (Test-Path -LiteralPath $BaseZip)) {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing -Uri $BaseZipUrl -OutFile $BaseZip
    }
}
if ((Get-FileHash -LiteralPath $BaseZip -Algorithm SHA256).Hash -ne $BaseZipSha256) { throw "The base zip $BaseZip does not match the pinned SHA-256, so nothing was built." }
$stage = Join-Path $bin 'stage'
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
[IO.Compression.ZipFile]::ExtractToDirectory($BaseZip, $stage)

# --- compile ---------------------------------------------------------------------------------------------
$csc = Get-ChildItem (Join-Path (Split-Path (Get-Command dotnet).Source -Parent) 'sdk') -Directory |
    Sort-Object { [version]($_.Name -replace '-.*$', '') } -Descending |
    ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $csc) { throw 'No C# compiler found in the .NET SDK. Install the .NET SDK from https://dot.net.' }
$dll = Join-Path $bin 'ShipbreakerCoop.dll'
# Same settings as build.ps1: C# 8, optimized, unsafe allowed, deterministic, against the game's assemblies and BepInEx.
$options = @('-nologo', '-target:library', '-langversion:8', '-optimize+', '-unsafe+', '-deterministic', '-nostdlib', '-noconfig', '-platform:anycpu', '-nowarn:CS1701,CS1702', "-out:`"$dll`"")
$options += Get-ChildItem -LiteralPath $managed -Filter *.dll | Sort-Object Name | ForEach-Object { "-r:`"$($_.FullName)`"" }
$options += 'BepInEx.dll', '0Harmony.dll' | ForEach-Object { "-r:`"$(Join-Path $stage "BepInEx\core\$_")`"" }
$options += Get-ChildItem -LiteralPath (Join-Path $repo 'src') -Recurse -Filter *.cs | Sort-Object FullName | ForEach-Object { "`"$($_.FullName)`"" }
$rsp = Join-Path $bin 'build.rsp'
[IO.File]::WriteAllLines($rsp, $options)
$compilerOutput = & dotnet $csc "@$rsp" 2>&1
$compilerOutput | Where-Object { "$_" -match ': (error|warning) ' } | ForEach-Object { Write-Host "$_" }
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

# --- pack ------------------------------------------------------------------------------------------------
Copy-Item -LiteralPath $dll -Destination (Join-Path $stage ($PluginEntry -replace '/', '\')) -Force
Copy-Item -LiteralPath (Join-Path $repo 'CHANGELOG.md') -Destination (Join-Path $stage 'changelog.txt') -Force
$zipPath = Join-Path $dist "ShipbreakerCoop_v$version.zip"
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
$prefix = $stage.TrimEnd('\').Length + 1
$files = Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object { $_.FullName.Substring($prefix) -replace '\\', '/' } |
    Sort-Object { $_ -eq 'winhttp.dll' }, { $_ }
$stream = [IO.File]::Open($zipPath, 'CreateNew')
try {
    $zip = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $files) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $stage ($name -replace '/', '\')), $name, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
Remove-Item -LiteralPath $stage -Recurse -Force

Write-Host "Built Shipbreaker Co-op $version"
Write-Host ("  {0}  ({1} bytes, SHA-256 {2})" -f $dll, (Get-Item -LiteralPath $dll).Length, (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLower())
Write-Host ("  {0}  ({1} bytes, SHA-256 {2})" -f $zipPath, (Get-Item -LiteralPath $zipPath).Length, (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLower())

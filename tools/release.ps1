<#
.SYNOPSIS
    Builds ShipbreakerCoop.dll with the .NET SDK's C# compiler and packs the player zip
    (BepInEx 5 mod loader + the mod), ready to attach to a GitHub release.

.DESCRIPTION
    Runs on Windows PowerShell 5.1 or later; needs the .NET SDK (dotnet) and the game installed.

    The mod loader, licenses and player guide are taken from the upstream v0.5.2 player zip, which is
    downloaded once into bin/ and only used if its SHA-256 matches the value pinned below. The mod DLL in it
    is replaced by the one built here, changelog.txt by this repository's CHANGELOG.md, its two credits for
    the original mod's astronaut model by credits for this fork's own, and the guide's paragraphs on updating,
    network use and files by ones that describe the self-updater.

    Rail contract
      Base zip   Used only when its SHA-256 equals $BaseZipSha256; anything else stops the build.
      Tests      tests/CoreTests must pass (they also read assets/Avatar.bin the way the mod does), or
                 nothing is built.
      Model      assets/Avatar.bin is embedded in the DLL. A missing file, or a DLL that turns out not to
                 contain exactly that file, stops the build: the mod would quietly draw the simple figures.
      Guide      The base zip's player guide is for the original mod's 0.5.2: its version, its credit for a
                 model this build does not contain, its pointer to a download this fork does not make and
                 its promises about network use and files (written before the mod could update itself) are
                 replaced. If a text to replace is not found exactly once, or an old one is still there
                 afterwards, nothing is packed.
      Output     dist/ShipbreakerCoop_v<version>.zip, entries with forward slashes, winhttp.dll written last
                 (the mod loader only switches on once every other file is in place). An older zip of the
                 same version is removed before anything else can stop the run, and the new one only gets
                 its name once it is complete, so dist/ never holds a zip that wrongly looks current.
      Version    Read from src/Plugin.cs; never typed twice.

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
$NoticesEntry = 'BepInEx/plugins/ShipbreakerCoop/licenses/THIRD-PARTY-NOTICES.txt'
$GuideEntry = 'README_ShipbreakerCoop.txt'
$ModelResource = 'ShipbreakerCoop.Avatar.bin'   # AvatarData.ResourceName

$repo = Split-Path $PSScriptRoot -Parent
$bin = Join-Path $repo 'bin'
$dist = Join-Path $repo 'dist'
$version = [regex]::Match([IO.File]::ReadAllText((Join-Path $repo 'src\Plugin.cs')), 'const string Version = "([0-9.]+)"').Groups[1].Value
if (-not $version) { throw 'Could not read the version from src/Plugin.cs.' }
$zipPath = Join-Path $dist "ShipbreakerCoop_v$version.zip"
foreach ($old in $zipPath, "$zipPath.partial") { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force } }
$managed = Join-Path $GameDir 'Shipbreaker_Data\Managed'
if (-not (Test-Path -LiteralPath (Join-Path $managed 'BBI.Unity.Game.dll'))) { throw "Game assemblies not found under $managed. Set -GameDir to your Hardspace: Shipbreaker folder." }
$model = Join-Path $repo 'assets\Avatar.bin'
if (-not (Test-Path -LiteralPath $model)) { throw 'assets\Avatar.bin (the astronaut model) is missing, so nothing was built. tools\avatar\make_avatar.py generates it.' }

# Runs a program and returns its output as text lines; $LASTEXITCODE alone says whether it worked. (Under 'Stop',
# Windows PowerShell 5.1 turns a program's first line on stderr into a terminating error, whatever its exit code.)
function Invoke-Native([scriptblock]$Command) { $ErrorActionPreference = 'Continue'; & $Command 2>&1 | ForEach-Object { "$_" } }

$testOutput = Invoke-Native { dotnet run -c Release --project (Join-Path $repo 'tests\CoreTests') }
if ($LASTEXITCODE -ne 0) { $testOutput | Select-Object -Last 15 | ForEach-Object { Write-Host $_ }; throw 'The tests failed, so nothing was built.' }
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
$options += "-resource:`"$model`",$ModelResource"
$options += Get-ChildItem -LiteralPath (Join-Path $repo 'src') -Recurse -Filter *.cs | Sort-Object FullName | ForEach-Object { "`"$($_.FullName)`"" }
$rsp = Join-Path $bin 'build.rsp'
[IO.File]::WriteAllLines($rsp, $options)
$compilerOutput = Invoke-Native { dotnet $csc "@$rsp" }
$compilerOutput | Where-Object { $_ -match ': (error|warning) ' } | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
# Checkpoint: read the model back out of the built DLL, so a build that lost or changed it cannot be packed.
$embedded = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll)).GetManifestResourceStream($ModelResource)
$embeddedBytes = New-Object IO.MemoryStream
if ($embedded) { $embedded.CopyTo($embeddedBytes); $embedded.Dispose() }
if (-not $embedded -or [Convert]::ToBase64String($embeddedBytes.ToArray()) -ne [Convert]::ToBase64String([IO.File]::ReadAllBytes($model))) {
    throw "The built DLL does not contain the astronaut model ($ModelResource) as it is in assets\Avatar.bin, so nothing was packed."
}

# --- pack ------------------------------------------------------------------------------------------------
Copy-Item -LiteralPath $dll -Destination (Join-Path $stage ($PluginEntry -replace '/', '\')) -Force
Copy-Item -LiteralPath (Join-Path $repo 'CHANGELOG.md') -Destination (Join-Path $stage 'changelog.txt') -Force
# The base zip's notices and player guide describe the original mod's 0.5.2: they credit its licensed astronaut
# model (this build contains the fork's own), carry its version and point to a download this fork does not make.
$notices = Join-Path $stage ($NoticesEntry -replace '/', '\')
$guide = Join-Path $stage $GuideEntry
Copy-Item -LiteralPath (Join-Path $repo 'licenses\THIRD-PARTY-NOTICES.txt') -Destination $notices -Force
$title = "SHIPBREAKER CO-OP  v$version  (experimental, fork)"
$guideEdits = @(
    @('(?m)\ASHIPBREAKER CO-OP  v0\.5\.2  \(experimental\)\r?\n=+$', "$title`n$('=' * $title.Length)"),
    @('Already have BepInEx 5 installed\? Use the "plugin only" download instead and\r?\ncopy its BepInEx folder into the game folder\.',
      "Updates: the mod updates itself when the game starts and tells you to restart`n(see WHAT THIS MOD DOES ON YOUR PC). Only the mod itself is updated that way:`nthis guide and changelog.txt stay as installed, and the newest changes are`nlisted on the mod's Releases page on GitHub. You can also run the one-click`ninstaller again, or copy the files from a newer zip over the old ones."),
    @('(?s)- Network: it only talks to the other players.*?no other internet access\.',
      ("- Network: it talks to the other players in your co-op lobby, through Steam's`n" +
       "  peer-to-peer networking (lobbies are friends-only). When the game starts it`n" +
       "  also asks GitHub whether this mod has a newer version and, if so, downloads`n" +
       "  and installs it; the new version is used the next time you start the game.`n" +
       "  (If the version you have was withdrawn, it goes back to the one before it.)`n" +
       "  GitHub sees your IP address and which version of the mod is asking, nothing`n" +
       "  else. You can switch this off in the F7 window (`"Update the mod`n" +
       "  automatically`"). It has no analytics and no other internet access.")),
    @('(?s)- Files it writes: its settings.*?Removing the mod returns the game to normal\.',
      ("- Files it writes: its settings (BepInEx\config\com.shipbreakercoop.mod.cfg),`n" +
       "  the BepInEx log, a temporary copy of the host's ship while joining and the`n" +
       "  updater's working files (BepInEx\cache), the save backups described above`n" +
       "  and, when it updates itself, its own file`n" +
       "  (BepInEx\plugins\ShipbreakerCoop\ShipbreakerCoop.dll).`n" +
       "- It doesn't change any of the game's own files; everything else happens in`n" +
       "  memory while the game runs. Removing the mod returns the game to normal.")),
    @('(?s)- Astronaut model:.*?(?=\r?\n- )',
      "- Astronaut model: made for this fork of the mod. The script that generates it`n  (tools/avatar/make_avatar.py) is in the fork's source code on GitHub, under the`n  mod's MIT License."),
    @('(?s)HOST\r?\n  1\. Load into a bay.*?4\. Your career save is never touched\.',
      ("HOST`n" +
       "  1. Load into a bay: Free Play, or your own Career shift.`n" +
       "  2. Press Esc and choose `"Co-op`", then `"Host co-op session`" and `"Invite`n" +
       "     friends`". The same panel shows who is in the lobby and where they are.`n" +
       "  3. Your ship is shared automatically with everyone who joins.`n" +
       "  4. Money and progress go to the host's save.`n" +
       "`n" +
       "FRIENDS`n" +
       "  1. On the main menu, choose `"Join friend`" and pick the friend who is`n" +
       "     hosting. Or accept the host's Steam invite, or right-click the host in`n" +
       "     your Steam friends list and choose `"Join Game`".`n" +
       "  2. The panel shows who is in the lobby. As soon as the host has a ship open,`n" +
       "     the game loads a bay for you and the host's ship is put in it. When the`n" +
       "     session ends you are back at the menu.`n" +
       "  3. If that leaves you waiting at the menu, start Free Play with any ship and`n" +
       "     join again: the host's ship then replaces yours.`n" +
       "  4. You'll see each other as astronauts with name tags, in your own player`n" +
       "     colours. Your career save is never touched.`n" +
       "`n" +
       "The line in the top-left corner says that the mod is loaded and what it is`n" +
       "doing (`"CO-OP $version  READY`", `"HOSTING 2/4`" and so on). The F7 window has`n" +
       "the same buttons and all the settings.")),
    @('(?m)^CHANGES IN 0\.5\.2\r?$', "Newer changes are listed in changelog.txt, next to this file.`n`n`nCHANGES IN 0.5.2")
)
$guideText = [IO.File]::ReadAllText($guide)
foreach ($guideEdit in $guideEdits) {
    $pattern = [regex]$guideEdit[0]
    if ($pattern.Matches($guideText).Count -ne 1) { throw "Nothing was packed: $GuideEntry in the base zip does not contain exactly one match for $($guideEdit[0])" }
    $guideText = $pattern.Replace($guideText, $guideEdit[1].Replace('$', '$$'))
}
[IO.File]::WriteAllText($guide, $guideText)
foreach ($file in $notices, $guide) {
    if ([IO.File]::ReadAllText($file) -match 'TurboSquid|levermanteam|plugin only|v0\.5\.2  \(experimental\)|no\s+auto-updater|only talks to the other players') { throw "Nothing was packed: $file still describes the original mod's download." }
}
$prefix = $stage.TrimEnd('\').Length + 1
$files = Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object { $_.FullName.Substring($prefix) -replace '\\', '/' } |
    Sort-Object { $_ -eq 'winhttp.dll' }, { $_ }
$stream = [IO.File]::Open("$zipPath.partial", 'CreateNew')
try {
    $zip = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $files) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $stage ($name -replace '/', '\')), $name, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
Move-Item -LiteralPath "$zipPath.partial" -Destination $zipPath
Remove-Item -LiteralPath $stage -Recurse -Force

Write-Host "Built Shipbreaker Co-op $version"
Write-Host ("  {0}  ({1} bytes, SHA-256 {2})" -f $dll, (Get-Item -LiteralPath $dll).Length, (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLower())
Write-Host ("  {0}  ({1} bytes, SHA-256 {2})" -f $zipPath, (Get-Item -LiteralPath $zipPath).Length, (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLower())

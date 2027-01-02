# Builds everything for a release. Nothing of it needs .NET where it is installed.
#   dist\Stream-Deck-Plugins.exe   the app that installs and updates the plugins
#   dist\plugins                   one file for each plugin, and plugins.json: the list that the app reads (see catalog.ps1)
#   dist\extensions                the Chrome extensions, for chrome-extensions. What is both a plugin and an extension has an installer there.
# -Only: the projects to build, such as Monitor,Hue. For a test; a release always has all of them.
# -Released: the list of plugins that are on GitHub now (publish.ps1). A plugin with the same version there is not built again: its file stays.
#   Always built: the app itself, and the plugins that are also inside an installer for chrome-extensions.
# -Extensions: a checkout of chrome-extensions. Without it, a fresh one is downloaded to out\chrome-extensions.
# The extensions that belong to a plugin have their source here; they are copied into that checkout (publish.ps1 pushes it).
param([string]$Extensions, [string[]]$Only, [string]$Released)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = "$root\dist"
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
$stages = "$root\out\stage" # out is ignored by git
if (Test-Path $stages) { Remove-Item $stages -Recurse -Force }
New-Item -ItemType Directory "$dist\plugins", "$dist\extensions", $stages | Out-Null
$tar = "$env:SystemRoot\System32\tar.exe" # also when run from Git Bash, whose own tar makes no zip

if (-not $Extensions) {
    $Extensions = "$root\out\chrome-extensions"
    if (Test-Path $Extensions) { Remove-Item $Extensions -Recurse -Force }
    git clone -q https://github.com/StanvanDaalen/chrome-extensions.git $Extensions
    if ($LASTEXITCODE -ne 0) { throw 'chrome-extensions could not be downloaded' }
}
$Extensions = (Resolve-Path $Extensions).Path
if (-not (Test-Path "$Extensions\volume-booster\manifest.json")) { throw "not a checkout of chrome-extensions: $Extensions" }

# F1 also runs on Linux under OpenDeck: its package carries a linux-x64 build in bin-linux as well
# (sdPlugin\manifest.linux.json points OpenDeck there; Stream Deck itself only reads manifest.json).
$file = @{} # project -> name of its file
$plugins = @(foreach ($p in ([IO.File]::ReadAllText("$root\catalog.json") | ConvertFrom-Json).groups.plugins) {
    $file[$p.project] = "$($p.file).streamDeckPlugin"
    if (-not $Only -or $p.project -in $Only) { @{ Project = $p.project; Id = (Get-Content "$root\$($p.project)\sdPlugin\manifest.json" -Raw | ConvertFrom-Json).UUID; File = $p.file; Linux = $p.project -eq 'F1'; Small = $p.project -eq 'Updates' } }
})

if ($Released) {
    $live = @{}; foreach ($p in ([IO.File]::ReadAllText($Released) | ConvertFrom-Json).groups.plugins) { $live[$p.id] = $p.version }
    $same = @($plugins | Where-Object { $_.Project -notin 'Updates', 'Setup', 'VPN', 'VideoSnapKeys' -and $live[$_.Id] -eq (Get-Content "$root\$($_.Project)\sdPlugin\manifest.json" -Raw | ConvertFrom-Json).Version })
    $plugins = @($plugins | Where-Object { $_ -notin $same })
    Write-Host "Not changed, so not built: $($same.Project -join ', ')"
}
foreach ($p in $plugins) {
    $dir = "$root\$($p.Project)"
    $publish = "$dir\publish"
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    # Plugin Updates runs on the .NET Framework that Windows has itself.
    if ($p.Small) { dotnet build "$dir\$($p.Project).csproj" -c Release -o $publish -v q --nologo -clp:ErrorsOnly }
    else { dotnet publish "$dir\$($p.Project).csproj" -c Release -r win-x64 --self-contained true -o $publish -v q --nologo -clp:ErrorsOnly }
    if ($LASTEXITCODE -ne 0) { throw "publish failed: $($p.Project)" }

    $stage = "$stages\$($p.Id).sdPlugin"
    New-Item -ItemType Directory -Force "$stage\bin" | Out-Null
    Copy-Item "$dir\sdPlugin\*" $stage -Recurse -Force
    Copy-Item "$publish\*" "$stage\bin" -Recurse -Force

    if ($p.Linux) {
        $publishLinux = "$dir\publish-linux"
        if (Test-Path $publishLinux) { Remove-Item $publishLinux -Recurse -Force }
        dotnet publish "$dir\$($p.Project).csproj" -c Release -r linux-x64 --self-contained true -o $publishLinux -v q --nologo -clp:ErrorsOnly
        if ($LASTEXITCODE -ne 0) { throw "publish failed: $($p.Project) (linux-x64)" }
        # OpenDeck makes the program executable itself before starting it (a zip made here has no Unix modes).
        New-Item -ItemType Directory -Force "$stage\bin-linux" | Out-Null
        Copy-Item "$publishLinux\*" "$stage\bin-linux" -Recurse -Force
    }

    # tar writes forward slashes in the archive, which Stream Deck needs.
    & $tar -a -c -f "$stages\$($p.File).zip" -C $stages "$($p.Id).sdPlugin"
    if ($LASTEXITCODE -ne 0) { throw "zip failed: $($p.File)" }
    Move-Item "$stages\$($p.File).zip" "$dist\plugins\$($p.File).streamDeckPlugin"
}
Copy-Item "$root\Updates\publish\StreamDeckPlugins.exe" "$dist\Stream-Deck-Plugins.exe"
if ($Only) { return }

# ---------- the Chrome extensions ----------

function Read-Manifest([string]$folder) { [IO.File]::ReadAllText("$folder\manifest.json") | ConvertFrom-Json }

# Source: here, copied to Folder in chrome-extensions; without it that repository has the source itself.
# Home: where Chrome loads it from, under %LOCALAPPDATA%; the plugin that has it inside uses the same one.
$chrome = @(
    @{ Folder = 'volume-booster'; Home = 'Volume Booster'; Zip = 'VolumeBooster'; About = 'Volume up to 600%, with settings for each website.' },
    @{ Folder = 'now-playing'; Source = 'VolumeLauncher\sdPlugin\chrome-extension'; Home = 'Stream Deck Now Playing'; Zip = 'NowPlaying'; About = 'Shows what a streaming site really plays, in Windows and on your Stream Deck.' },
    @{ Folder = 'setup'; Source = 'Setup\sdPlugin\chrome-extension'; Home = 'Stream Deck Setup'; Zip = 'Setup'; About = 'Saves the tabs of each Chrome window and opens them again.' },
    @{ Folder = 'vpn'; Source = 'VPN\sdPlugin\chrome-extension'; Home = 'Stream Deck VPN'; Zip = 'VPN'; VersionInName = $true; About = 'Sends Chrome through the VPN.' },
    @{ Folder = 'video-snap'; Source = 'VideoSnap\extension'; Home = 'VideoSnap\extension'; About = 'A video on one side of the screen, the rest free. With its Windows helper.' }
)
# An extension that is not in the list would stay out without anyone noticing.
Get-ChildItem $root -Directory | ForEach-Object { "$($_.Name)\sdPlugin\chrome-extension" } | Where-Object { (Test-Path "$root\$_\manifest.json") -and $_ -notin $chrome.Source } |
    ForEach-Object { throw "Chrome extension not in the list of package.ps1: $_" }

$extension = @{}
foreach ($x in $chrome) {
    $target = "$Extensions\$($x.Folder)"
    if ($x.Source) {
        if (Test-Path $target) { Remove-Item $target -Recurse -Force }
        Copy-Item "$root\$($x.Source)" $target -Recurse
    }
    $x.Manifest = Read-Manifest $target
    $extension[$x.Folder] = $x
    if (-not $x.Zip) { continue } # Video Snap does not work without its helper
    $stage = "$stages\extension-$($x.Folder)"
    Copy-Item $target $stage -Recurse
    Remove-Item "$stage\README.md" -ErrorAction SilentlyContinue
    if ($x.VersionInName) {
        # The same as Sync in VPN\src\Chrome.cs: Chrome only takes new code in a background file with another name.
        $text = [IO.File]::ReadAllText("$stage\manifest.json")
        $name = "background-$($x.Manifest.version).js"
        if (-not $text.Contains('"background.js"')) { throw "no background.js in $($x.Source)" }
        Rename-Item "$stage\background.js" $name
        [IO.File]::WriteAllText("$stage\manifest.json", $text.Replace('"background.js"', "`"$name`""))
    }
    & $tar -a -c -f "$dist\extensions\$($x.Zip).zip" -C $stage (Get-ChildItem $stage -Name)
    if ($LASTEXITCODE -ne 0) { throw "zip failed: $($x.Zip)" }
}

# ---------- the installers, one for each plugin or extension that needs more than a double click ----------

function New-Part($project, [string]$file, [bool]$optional) {
    $m = Read-Manifest "$root\$project\sdPlugin"
    @{ id = $m.UUID; name = $m.Name; about = $m.Description; version = $m.Version; file = $file; optional = $optional }
}
function New-ExtensionPart([string]$folder, [string]$file, [bool]$optional) {
    $x = $extension[$folder]
    @{ folder = $x.Home; name = $x.Manifest.name; about = $x.About; version = $x.Manifest.version; file = $file; optional = $optional }
}
function New-Installer([string]$out, [string]$title, $parts, [string[]]$files, [string[]]$after = @()) {
    & "$root\Installer\build.ps1" -Out $out -Info @{ title = $title; parts = @($parts); after = @($after) } -Files $files
}
$plug = "$dist\plugins"; $ext = "$dist\extensions"

New-Installer "$ext\Install-VolumeBooster.exe" 'Volume Booster' (New-ExtensionPart 'volume-booster' 'VolumeBooster.zip') "$ext\VolumeBooster.zip"
New-Installer "$ext\Install-NowPlaying.exe" 'Stream Deck Now Playing' (New-ExtensionPart 'now-playing' 'NowPlaying.zip') "$ext\NowPlaying.zip"
New-Installer "$ext\Install-Setup.exe" 'Setup' @((New-Part 'Setup' $file.Setup), (New-ExtensionPart 'setup' 'Setup.zip')) "$plug\$($file.Setup)", "$ext\Setup.zip"
New-Installer "$ext\Install-VPNControl.exe" 'VPN Control' @((New-Part 'VPN' $file.VPN), (New-ExtensionPart 'vpn' 'VPN.zip')) "$plug\$($file.VPN)", "$ext\VPN.zip"
# Video Snap: its helper, extension and keys are in one program that can also install without windows (VideoSnap\host\Setup.cs).
$snap = "$plug\" + [IO.Path]::ChangeExtension($file.VideoSnapKeys, '.exe')
& "$root\VideoSnap\build.ps1" -Keys "$plug\$($file.VideoSnapKeys)" -Out $snap
Remove-Item "$plug\$($file.VideoSnapKeys)"
Copy-Item $snap "$stages\VideoSnapSetup.exe"
New-Installer "$ext\Install-VideoSnap.exe" 'Video Snap' @((New-ExtensionPart 'video-snap' 'VideoSnapSetup.exe'), (New-Part 'VideoSnapKeys' 'VideoSnapSetup.exe' $true)) "$stages\VideoSnapSetup.exe"

# The list for the app, and the tables in README.md.
$with = foreach ($x in $chrome) { @{ id = $x.Folder; name = $x.Manifest.name; version = $x.Manifest.version; folder = $x.Home; zip = $(if ($x.Zip) { "$($x.Zip).zip" }) } }
& "$root\catalog.ps1" -Out $plug -Files $plug -Extensions $ext -ExtensionParts $with -Released $Released
Move-Item "$plug\page.md" "$dist\page.md"

# What this release of the extensions has: publish.ps1 makes a new one when it changes.
$versions = [ordered]@{}
foreach ($x in $chrome) { $versions[$x.Manifest.name] = $x.Manifest.version }
foreach ($p in 'Setup', 'VPN', 'VideoSnapKeys') { $m = Read-Manifest "$root\$p\sdPlugin"; $versions["$($m.Name) (plugin)"] = $m.Version }
[IO.File]::WriteAllText("$Extensions\versions.json", ($versions | ConvertTo-Json).Replace("`r`n", "`n") + "`n")
Remove-Item $stages -Recurse -Force

Get-ChildItem $dist -File -Recurse | ForEach-Object { '{0}  {1:N1} MB' -f $_.FullName.Substring($dist.Length + 1), ($_.Length / 1MB) }

# Builds everything for a release, in two folders, one for each repository on GitHub. Nothing of it needs .NET where it is installed.
#   dist\plugins      the Stream Deck plugins, for streamdeck-plugins
#   dist\extensions   the Chrome extensions, for chrome-extensions
# What is both a plugin and an extension is in both. What needs more than a double click has an installer of its own.
# -Extensions: a checkout of chrome-extensions. Without it, a fresh one is downloaded to out\chrome-extensions.
# The extensions that belong to a plugin have their source here; they are copied into that checkout (publish.ps1 pushes it).
param([string]$Extensions)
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

$plugins = @(
    @{ Project = 'VolumeLauncher'; Id = 'com.stan.gamevolume'; File = 'VolumeLauncher' },
    @{ Project = 'Scarlett'; Id = 'com.stan.scarlett'; File = 'ScarlettSwitch' },
    @{ Project = 'Monitor'; Id = 'com.stan.monitor'; File = 'Monitor' },
    @{ Project = 'Spotify'; Id = 'com.stan.spotify'; File = 'BetterSpotifyDial' },
    @{ Project = 'ConsoleAudioDial'; Id = 'com.stan.ps5'; File = 'ConsoleAudioDial' },
    @{ Project = 'Discord'; Id = 'com.stan.discord'; File = 'DiscordControl' },
    @{ Project = 'Hue'; Id = 'com.stan.hue'; File = 'HueControl' },
    @{ Project = 'Sonos'; Id = 'com.stan.sonos'; File = 'SonosControl' },
    @{ Project = 'VPN'; Id = 'com.stan.vpn'; File = 'VPNControl' },
    @{ Project = 'DialStack'; Id = 'com.stan.dialstack'; File = 'HoldDialStack' },
    @{ Project = 'Setup'; Id = 'com.stan.setup'; File = 'Setup' },
    @{ Project = 'PcStats'; Id = 'com.stan.pcstats'; File = 'PcStats' },
    @{ Project = 'Camera'; Id = 'com.stan.camera'; File = 'CameraControl' },
    @{ Project = 'Clipper'; Id = 'com.stan.clipper'; File = 'ClipperControl' },
    @{ Project = 'VideoSnapKeys'; Id = 'com.stan.videosnap'; File = 'VideoSnap' },
    @{ Project = 'Obs'; Id = 'com.stan.obs'; File = 'ObsControl' },
    @{ Project = 'Calendar'; Id = 'com.stan.calendar'; File = 'Calendar' },
    @{ Project = 'Pages'; Id = 'com.stan.pages'; File = 'Pages' },
    @{ Project = 'PullRequests'; Id = 'com.stan.pullrequests'; File = 'PullRequests' },
    # F1 also runs on Linux under OpenDeck: its package carries a linux-x64 build in bin-linux as well
    # (sdPlugin\manifest.linux.json points OpenDeck there; Stream Deck itself only reads manifest.json).
    @{ Project = 'F1'; Id = 'com.stan.f1'; File = 'F1'; Linux = $true }
)

foreach ($p in $plugins) {
    $dir = "$root\$($p.Project)"
    $publish = "$dir\publish"
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    dotnet publish "$dir\$($p.Project).csproj" -c Release -r win-x64 --self-contained true -o $publish -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw "publish failed: $($p.Project)" }

    $stage = "$stages\$($p.Id).sdPlugin"
    New-Item -ItemType Directory -Force "$stage\bin" | Out-Null
    Copy-Item "$dir\sdPlugin\*" $stage -Recurse -Force
    Copy-Item "$publish\*" "$stage\bin" -Recurse -Force

    if ($p.Linux) {
        $publishLinux = "$dir\publish-linux"
        if (Test-Path $publishLinux) { Remove-Item $publishLinux -Recurse -Force }
        dotnet publish "$dir\$($p.Project).csproj" -c Release -r linux-x64 --self-contained true -o $publishLinux -v q --nologo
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
New-Installer "$plug\Install-VolumeLauncher.exe" 'Volume & Launcher' @((New-Part 'VolumeLauncher' 'VolumeLauncher.streamDeckPlugin'), (New-ExtensionPart 'now-playing' 'NowPlaying.zip' $true)) "$plug\VolumeLauncher.streamDeckPlugin", "$ext\NowPlaying.zip"
New-Installer "$plug\Install-Setup.exe" 'Setup' @((New-Part 'Setup' 'Setup.streamDeckPlugin'), (New-ExtensionPart 'setup' 'Setup.zip')) "$plug\Setup.streamDeckPlugin", "$ext\Setup.zip"
New-Installer "$plug\Install-VPNControl.exe" 'VPN Control' @((New-Part 'VPN' 'VPNControl.streamDeckPlugin'), (New-ExtensionPart 'vpn' 'VPN.zip')) "$plug\VPNControl.streamDeckPlugin", "$ext\VPN.zip"
New-Installer "$plug\Install-ScarlettSwitch.exe" 'Scarlett Switch' (New-Part 'Scarlett' 'ScarlettSwitch.streamDeckPlugin') "$plug\ScarlettSwitch.streamDeckPlugin" @(
    'Connect your Scarlett (4th generation), then place a Scarlett Switch key or dial and press it. The plugin makes its MIDI port.',
    'In Focusrite Control 2, turn on MIDI control and choose the port FC2 MIDI Control.',
    'In the settings of the key or dial, Focusrite shows whether everything was found.')
# Video Snap: its helper, extension and keys are in one program that can also install without windows (VideoSnap\host\Setup.cs).
& "$root\VideoSnap\build.ps1" -Keys "$plug\VideoSnap.streamDeckPlugin" -Out "$stages\VideoSnapSetup.exe"
Remove-Item "$plug\VideoSnap.streamDeckPlugin"
New-Installer "$plug\Install-VideoSnap.exe" 'Video Snap' @((New-ExtensionPart 'video-snap' 'VideoSnapSetup.exe'), (New-Part 'VideoSnapKeys' 'VideoSnapSetup.exe' $true)) "$stages\VideoSnapSetup.exe"
Copy-Item "$plug\Install-Setup.exe", "$plug\Install-VPNControl.exe", "$plug\Install-VideoSnap.exe" $ext

# What this release of the extensions has: publish.ps1 makes a new one when it changes.
$versions = [ordered]@{}
foreach ($x in $chrome) { $versions[$x.Manifest.name] = $x.Manifest.version }
foreach ($p in 'Setup', 'VPN', 'VideoSnapKeys') { $m = Read-Manifest "$root\$p\sdPlugin"; $versions["$($m.Name) (plugin)"] = $m.Version }
[IO.File]::WriteAllText("$Extensions\versions.json", ($versions | ConvertTo-Json).Replace("`r`n", "`n") + "`n")
Remove-Item $stages -Recurse -Force

Get-ChildItem $dist -File -Recurse | ForEach-Object { '{0}  {1:N1} MB' -f $_.FullName.Substring($dist.Length + 1), ($_.Length / 1MB) }

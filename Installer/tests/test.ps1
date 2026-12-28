# Tests the installers from dist\ in a made-up user folder: nothing goes to the real Stream Deck or Chrome. First run package.ps1.
# Without -Part, all parts run at the same time, each with a folder of its own.
param([string]$Part)
$ErrorActionPreference = 'Stop'
$parts = 'folders', 'plugin', 'versions', 'extension', 'elsewhere', 'snap'
if (-not $Part) {
    $jobs = foreach ($p in $parts) { Start-Job -Name $p -ArgumentList $PSCommandPath, $p { param($file, $p) powershell -NoProfile -ExecutionPolicy Bypass -File $file -Part $p; "exit $LASTEXITCODE" } }
    $lines = $jobs | Wait-Job | ForEach-Object { Receive-Job $_ }
    $jobs | Remove-Job
    $lines | Where-Object { $_ -notlike 'exit *' }
    if (@($lines | Where-Object { $_ -eq 'exit 0' }).Count -ne $parts.Count) { 'NOT GOOD'; exit 1 }
    'All good'
    exit 0
}
$root = Split-Path (Split-Path $PSScriptRoot)
$plugins = "$root\dist\plugins"; $extensions = "$root\dist\extensions"
$work = Join-Path ([IO.Path]::GetTempPath()) ('installer-test-' + [Guid]::NewGuid().ToString('N'))
$pc = "$work\pc-$([Guid]::NewGuid().ToString('N'))"
$key = "HKCU:\Software\StanInstallTest\$(Split-Path $pc -Leaf)"
$script:bad = 0
$env:STAN_INSTALL_TEST = $pc

function Version($folder, $what = 'version') { ([IO.File]::ReadAllText("$root\$folder\manifest.json") | ConvertFrom-Json).$what }
function Text($file, $text) { New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null; [IO.File]::WriteAllText($file, $text) }
function Reset([switch]$StreamDeck, [switch]$Confirm) {
    if (Test-Path $pc) { Remove-Item $pc -Recurse -Force }
    Remove-Item $key -Recurse -ErrorAction SilentlyContinue
    New-Item -ItemType Directory "$pc\Roaming\Elgato\StreamDeck\Plugins", "$pc\Local\Google\Chrome\User Data\Default" | Out-Null
    if ($StreamDeck) { Text "$pc\programs.txt" 'Elgato Stream Deck=7.1.0' }
    if ($Confirm) { Text "$pc\confirm.txt" '' } # stands for the click in Stream Deck
}
function HavePlugin($id, $version) { Text "$pc\Roaming\Elgato\StreamDeck\Plugins\$id.sdPlugin\manifest.json" "{ ""Version"": ""$version"" }" }
function PluginVersion($id) { ([IO.File]::ReadAllText("$pc\Roaming\Elgato\StreamDeck\Plugins\$id.sdPlugin\manifest.json") | ConvertFrom-Json).Version }
function HaveFolder($folder, $name, $version) { Text "$folder\manifest.json" "{ ""name"": ""$name"", ""version"": ""$version"" }" }
function FolderVersion($folder) { ([IO.File]::ReadAllText("$folder\manifest.json") | ConvertFrom-Json).version }
# What Chrome writes down after Load unpacked.
function InChrome([string[]]$folders, $off = @()) {
    $all = @{}; $n = 0
    foreach ($f in $folders) { $n++; $all["id$n"] = @{ location = 4; path = $f; disable_reasons = @($off) } }
    Text "$pc\Local\Google\Chrome\User Data\Default\Secure Preferences" (@{ extensions = @{ settings = $all } } | ConvertTo-Json -Depth 6)
}
# The state of each part, in order, such as "Ok Load*"; the star means ticked. The notes go to $script:notes.
function Run($exe, $what) {
    $out = "$work\out.txt"; if (Test-Path $out) { Remove-Item $out }
    Start-Process $exe -ArgumentList $what, "`"$out`"" -Wait
    $lines = @([IO.File]::ReadAllLines($out) | ForEach-Object { $c = $_ -split "`t"; [pscustomobject]@{ State = $c[1] + $(if ($c[3]) { '*' }); Note = $c[4] } })
    $script:notes = $lines.Note -join ' '
    $lines.State -join ' '
}
function Check($exe) { Run $exe '--check' }
function Install($exe) { Run $exe '--install' }
function Is($what, $value, $expected) {
    if ("$value" -eq "$expected") { "  ok    $what" } else { $script:bad++; "  WRONG $what`: '$value', expected '$expected'" }
}

New-Item -ItemType Directory $work | Out-Null
try {
    if ($Part -eq 'folders') {
        'The two folders'
        Is 'plugins' (@(Get-ChildItem "$plugins\*.streamDeckPlugin").Count) 17
        Is 'installers of plugins' ((Get-ChildItem "$plugins\*" -Exclude *.streamDeckPlugin | ForEach-Object Name | Sort-Object) -join ' ') 'Install-ScarlettSwitch.exe Install-Setup.exe Install-VideoSnap.exe Install-VolumeLauncher.exe Install-VPNControl.exe'
        Is 'extensions' ((Get-ChildItem $extensions | ForEach-Object Name | Sort-Object) -join ' ') 'Install-NowPlaying.exe Install-Setup.exe Install-VideoSnap.exe Install-VolumeBooster.exe Install-VPNControl.exe NowPlaying.zip Setup.zip VolumeBooster.zip VPN.zip'

        'Scarlett Switch'
        $scarlett = "$plugins\Install-ScarlettSwitch.exe"
        Reset
        Is 'everything is missing and ticked' (Check $scarlett) 'Missing* Missing* Missing* Missing*'
        Text "$pc\programs.txt" "Elgato Stream Deck=7.1.0`nFocusrite Control 2=1.0`nWindows MIDI Services Tools=1.0"; Text "$pc\confirm.txt" ''
        Is 'with the programs only the plugin is left' (Check $scarlett) 'Ok Ok Ok Missing*'
        Is 'and installs' (Install $scarlett) 'Ok Ok Ok Ok'
    }
    if ($Part -eq 'plugin') {
        'A plugin with its extension (Setup)'
        $setup = "$plugins\Install-Setup.exe"
        Reset
        Is 'nothing there' (Check $setup) 'Missing* Missing* Missing*'
        Is 'without Stream Deck no plugin' ((Install $setup) -split ' ')[1] 'Failed*'
        Reset -StreamDeck
        Is 'not confirmed in Stream Deck' ((Install $setup) -split ' ')[1] 'Waiting*'
        Reset -StreamDeck -Confirm
        Is 'installed, Chrome is left' (Install $setup) 'Ok Ok Load*'
        Is 'the right plugin' (PluginVersion 'com.stan.setup') (Version 'Setup\sdPlugin' 'Version')
        Is 'the extension is ready' (FolderVersion "$pc\Local\Stream Deck Setup") (Version 'Setup\sdPlugin\chrome-extension')
        InChrome "$pc\Local\Stream Deck Setup"
        Is 'complete once Chrome has it' (Check $setup) 'Ok Ok Ok'
    }
    if ($Part -eq 'versions') {
        'Older and newer plugins (Volume & Launcher)'
        $volume = "$plugins\Install-VolumeLauncher.exe"
        Reset -StreamDeck -Confirm
        Is 'the first time the extension comes along' (Check $volume) 'Ok Missing* Missing*'
        HavePlugin 'com.stan.gamevolume' '1.0.0.0'
        Is 'old is ticked, an extension left out before is not' (Check $volume) 'Ok Old* Missing'
        Is 'old is updated' (Install $volume) 'Ok Ok Missing'
        Is 'to the right version' (PluginVersion 'com.stan.gamevolume') (Version 'VolumeLauncher\sdPlugin' 'Version')
        HavePlugin 'com.stan.gamevolume' '99.0.0.0'
        Is 'newer is fine' (Install $volume) 'Ok Ok Missing'
        Is 'newer is kept' (PluginVersion 'com.stan.gamevolume') '99.0.0.0'
    }
    if ($Part -eq 'extension') {
        'Extensions'
        $booster = "$extensions\Install-VolumeBooster.exe"; $folder = "$pc\Local\Volume Booster"
        Reset
        Is 'Volume Booster needs no Stream Deck' (Install $booster) 'Load*'
        InChrome $folder
        Is 'complete once Chrome has it' (Check $booster) 'Ok'
        InChrome $folder 1
        Check $booster | Out-Null
        Is 'turned off in Chrome is said' ($notes -like '*turned off*') $true
        InChrome $folder
        $new = FolderVersion $folder
        HaveFolder $folder 'Mijn Volume Booster' '1.0.0'
        Is 'old is seen' (Check $booster) 'Old*'
        Is 'and updated in its place' "$(Install $booster) $(FolderVersion $folder)" "Ok $new"
        HaveFolder $folder 'Mijn Volume Booster' '99.0.0'
        Is 'newer is kept' "$(Install $booster) $(FolderVersion $folder)" 'Ok 99.0.0'
        Reset
        Is 'Now Playing' (Install "$extensions\Install-NowPlaying.exe") 'Load*'
        Reset -StreamDeck -Confirm
        Is 'VPN' (Install "$extensions\Install-VPNControl.exe") 'Ok Ok Load*'
        Is 'VPN: the background file has the version' (Test-Path "$pc\Local\Stream Deck VPN\background-$(Version 'VPN\sdPlugin\chrome-extension').js") $true
    }
    if ($Part -eq 'elsewhere') {
        'Loaded from another folder'
        $now = "$extensions\Install-NowPlaying.exe"; $version = Version 'VolumeLauncher\sdPlugin\chrome-extension'
        Reset
        HaveFolder "$pc\mine" 'Stream Deck Now Playing' $version; InChrome "$pc\mine"
        Is 'the same version is fine' (Check $now) 'Ok'
        HaveFolder "$pc\mine" 'Stream Deck Now Playing' '1.0.0'
        Is 'an old one stays until Chrome has the new one' (Install $now) 'Old*'
        Is 'the new one is ready' (FolderVersion "$pc\Local\Stream Deck Now Playing") $version
        Is 'that folder is not touched' (FolderVersion "$pc\mine") '1.0.0'
    }
    if ($Part -eq 'snap') {
        'Video Snap'
        $snap = "$extensions\Install-VideoSnap.exe"
        Reset
        Is 'without Stream Deck no keys' (Check $snap) 'Missing*'
        Is 'installs' (Install $snap) 'Load*'
        $json = (Get-Item "$key\nl.stan.sidevideo").GetValue('')
        Is 'its helper is registered' (Test-Path ([IO.File]::ReadAllText($json) | ConvertFrom-Json).path) $true
        InChrome "$pc\Local\VideoSnap\extension"
        Is 'complete once Chrome has it' (Check $snap) 'Ok'
        Remove-Item $key -Recurse
        Is 'a missing helper is seen' (Check $snap) 'Old*'
        Is 'and repaired' (Install $snap) 'Ok'
        Reset -StreamDeck -Confirm
        Is 'with a Stream Deck also the keys' (Install $snap) 'Load* Ok Ok'
        Is 'the right keys' (PluginVersion 'com.stan.videosnap') (Version 'VideoSnapKeys\sdPlugin' 'Version')
    }
}
finally {
    Remove-Item $key -Recurse -ErrorAction SilentlyContinue
    $env:STAN_INSTALL_TEST = $null
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
exit [int][bool]$script:bad

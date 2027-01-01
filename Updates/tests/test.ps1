# Tests the app with the files in dist\plugins, in a made-up user folder: nothing goes to the real Stream Deck or Chrome. First run package.ps1.
# The key: python Updates\tests\deck.py
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
$exe = "$root\dist\Stream-Deck-Plugins.exe"
$pc = Join-Path ([IO.Path]::GetTempPath()) ('store-test-' + [Guid]::NewGuid().ToString('N'))
$out = "$pc\out.txt"
$script:bad = 0
$env:STAN_INSTALL_TEST = $pc
function Text($file, $text) { New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null; [IO.File]::WriteAllText($file, $text) }
function Have($id, $version) { Text "$pc\Roaming\Elgato\StreamDeck\Plugins\$id.sdPlugin\manifest.json" "{ ""Version"": ""$version"" }" }
function Version($id) { ([IO.File]::ReadAllText("$pc\Roaming\Elgato\StreamDeck\Plugins\$id.sdPlugin\manifest.json") | ConvertFrom-Json).Version }
function Run([string[]]$with) {
    if (Test-Path $out) { Remove-Item $out }
    Start-Process $exe -ArgumentList $with -Wait
    $all = @{}
    [IO.File]::ReadAllLines($out) | ForEach-Object { $c = $_ -split "`t"; $all[$c[0] -replace '^com\.stan\.'] = [pscustomobject]@{ State = $c[1]; Extension = $c[3]; Todo = $c[4]; Note = $c[5] } }
    $all
}
function Check { Run '--check', "`"$out`"" }
function Get-Plugins([string]$ids) { Run '--install', $ids, '--out', "`"$out`"" }
function Is($what, $value, $expected) { if ("$value" -eq "$expected") { "ok    $what" } else { $script:bad++; "WRONG $what`: '$value', expected '$expected'" } }
try {
    New-Item -ItemType Directory "$pc\Roaming\Elgato\StreamDeck\Plugins", "$pc\Local\Google\Chrome\User Data\Default" | Out-Null
    New-Item -ItemType Junction "$pc\release" -Target "$root\dist\plugins" | Out-Null
    Text "$pc\programs.txt" 'Elgato Stream Deck=7.1.0'
    Text "$pc\confirm.txt" '' # stands for the click in Stream Deck
    $list = [IO.File]::ReadAllText("$root\dist\plugins\plugins.json") | ConvertFrom-Json
    $all = @($list.groups.plugins)

    Is 'every plugin has a file, and every file a plugin' (@(Compare-Object $all.file @(Get-ChildItem "$root\dist\plugins" -Exclude plugins.json | ForEach-Object Name)).Count) 0
    Is 'the fingerprints are right' (@($all | Where-Object { (Get-FileHash "$root\dist\plugins\$($_.file)").Hash -ne $_.sha256 }).Count) 0
    $now = Check
    Is 'nothing is there' (@($now.Values | Where-Object State -ne 'Missing').Count) 0

    $now = Get-Plugins 'com.stan.monitor,com.stan.updates'
    Is 'two plugins, and no others' ((@($now.Keys | Where-Object { $now[$_].State -eq 'Ok' }) | Sort-Object) -join ' ') 'monitor updates'
    Have 'com.stan.monitor' '1.0.0.0'; Have 'com.stan.hue' '99.0.0.0'; Have 'com.stan.gamevolume' '1.0.0.0'
    $now = Check
    Is 'old ones have an update' ((@($now.Keys | Where-Object { $now[$_].Todo -eq 'update' }) | Sort-Object) -join ' ') 'gamevolume monitor'
    $now = Get-Plugins 'updates'
    Is 'update all' (@($now.Values | Where-Object Todo -eq 'update').Count) 0
    Is 'to the version in the list' (Version 'com.stan.monitor') ($all | Where-Object id -eq 'com.stan.monitor').version
    Is 'a newer one is kept' (Version 'com.stan.hue') '99.0.0.0'
    Is 'an optional extension that was left out is not pushed' $now.gamevolume.Extension 'Missing'
    Is 'and the plugin counts as complete' $now.gamevolume.Todo ''

    $now = Get-Plugins 'com.stan.vpn,com.stan.videosnap'
    Is 'the extension comes along; loading it in Chrome is left' "$($now.vpn.State) $($now.vpn.Extension) $($now.vpn.Todo)" 'Ok Load unfinished'
    Is 'its background file has the version' (@(Get-ChildItem "$pc\Local\Stream Deck VPN\background-*.js").Count) 1
    Is 'Video Snap: the keys and the extension from one file' "$($now.videosnap.State) $($now.videosnap.Extension)" 'Ok Load'

    $now = Get-Plugins 'volume-booster'
    Is 'an extension without a plugin: loading it in Chrome is left' "$($now.'volume-booster'.State) $($now.'volume-booster'.Todo)" 'Load unfinished'
    Text "$pc\mine\manifest.json" '{ "name": "Mijn Volume Booster", "version": "1.0.0" }'
    Text "$pc\Local\Google\Chrome\User Data\Default\Secure Preferences" (@{ extensions = @{ settings = @{ a = @{ location = 4; path = "$pc\mine" } } } } | ConvertTo-Json -Depth 6)
    Is 'an old one has an update' (Check).'volume-booster'.Todo 'update'

    Remove-Item "$pc\confirm.txt"
    Is 'not confirmed in Stream Deck is said' (Get-Plugins 'com.stan.calendar').calendar.Note 'Not confirmed in Stream Deck yet. Click Install to ask again.'
}
finally {
    Remove-Item "HKCU:\Software\StanInstallTest\$(Split-Path $pc -Leaf)" -Recurse -ErrorAction SilentlyContinue
    $env:STAN_INSTALL_TEST = $null
    if (Test-Path "$pc\release") { [IO.Directory]::Delete("$pc\release") } # the link, not what it links to
    Remove-Item $pc -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:bad) { "$($script:bad) WRONG"; exit 1 } else { 'All good' }

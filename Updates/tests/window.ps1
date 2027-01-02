# The window, used with a mouse and keyboard that are made up, off the screen and with a made-up PC. First: dotnet build Updates/Updates.csproj -c Release -o Updates/out
#   -List <folder with plugins.json>   -Pictures <folder>
param([string]$List = "$PSScriptRoot\..\..\dist\plugins", [string]$Pictures)
$ErrorActionPreference = 'Stop'
$pc = Join-Path ([IO.Path]::GetTempPath()) ('store-window-' + [Guid]::NewGuid().ToString('N'))
$env:STAN_INSTALL_TEST = $pc
$script:bad = 0
function Text($file, $text) { New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null; [IO.File]::WriteAllText($file, $text) }
function Have($id, $version) { Text "$pc\Roaming\Elgato\StreamDeck\Plugins\$id.sdPlugin\manifest.json" "{ ""Version"": ""$version"" }" }
function Is($what, $value, $expected) { if ("$value" -eq "$expected") { "ok    $what" } else { $script:bad++; "WRONG $what`: '$value', expected '$expected'" } }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, System.IO.Compression, System.IO.Compression.FileSystem
Text "$pc\programs.txt" 'Elgato Stream Deck=7.1.0'
Text "$pc\confirm.txt" ''
Text "$pc\release\plugins.json" ([IO.File]::ReadAllText("$List\plugins.json"))
$known = [IO.File]::ReadAllText("$List\plugins.json") | ConvertFrom-Json
# Small files in place of the real ones: what the window does does not depend on them.
foreach ($p in $known.groups.plugins) {
    Text "$pc\made\$($p.id).sdPlugin\manifest.json" "{ ""Version"": ""$($p.version)"" }"
    if ($p.file -like '*.streamDeckPlugin') { [IO.Compression.ZipFile]::CreateFromDirectory("$pc\made\$($p.id).sdPlugin", "$pc\release\$($p.file)", 'Fastest', $true) }
}
Have 'com.stan.monitor' '1.0.0.0'; Have 'com.stan.hue' '0.9.0.0'; Have 'com.stan.pages' '99.0.0.0'

$all = [Reflection.BindingFlags]'Instance,Static,NonPublic,Public'
$type = [Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\out\StreamDeckPlugins.exe").Path).GetType('PluginStore.Store')
$w = $type.GetConstructors($all)[0].Invoke(@($null, $false, $null))
function Get-Of($name) { $type.GetField($name, $all).GetValue($w) }
function Run($name, [object[]]$with) { $type.GetMethod($name, $all).Invoke($w, [object[]]@($with | ForEach-Object { $_.PSObject.BaseObject })) }
function Pump([int]$ms = 60) { $t = [Diagnostics.Stopwatch]::StartNew(); do { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 5 } while ($t.ElapsedMilliseconds -lt $ms) }
function Until($what, [scriptblock]$so, [int]$ms = 15000) { $t = [Diagnostics.Stopwatch]::StartNew(); while (-not (& $so) -and $t.ElapsedMilliseconds -lt $ms) { Pump 20 }; Is $what ([bool](& $so)) $true }
function Draw { $b = New-Object Drawing.Bitmap $w.Width, $w.Height; $w.DrawToBitmap($b, (New-Object Drawing.Rectangle 0, 0, $w.Width, $w.Height)); $b }
function Shot($name) { $b = Draw; if ($Pictures) { $b.Save("$Pictures\$name.png") }; $b.Dispose() }
function Spots { $b = Draw; $b.Dispose(); foreach ($s in (Get-Of '_spots')) { $t = $s.GetType(); [pscustomobject]@{ Id = $t.GetField('Id').GetValue($s); Name = $t.GetField('Name').GetValue($s); Box = $t.GetField('Box').GetValue($s); Off = $t.GetField('Off').GetValue($s) } } }
function Spot($id) { Spots | Where-Object Id -eq $id | Select-Object -Last 1 }
function Click($id) {
    $s = Spot $id
    if (-not $s) { $script:bad++; "WRONG no $id to click"; return }
    $e = New-Object Windows.Forms.MouseEventArgs 'Left', 1, ($s.Box.X + [int]($s.Box.Width / 2)), ($s.Box.Y + [int]($s.Box.Height / 2)), 0
    Run 'OnMouseMove' @(, $e); Run 'OnMouseDown' @(, $e); Run 'OnMouseUp' @(, $e); Pump 30
}
function Press([string]$keys) { $m = New-Object Windows.Forms.Message; [void](Run 'ProcessCmdKey' @($m, [Windows.Forms.Keys]$keys)); Pump 30 }
function Status { $s = Run 'Status' @(); $s.GetType().GetField('Head').GetValue($s) }
function Fold($id) { (Get-Of '_fold')[$id] }
try {
    $w.ShowInTaskbar = $false; $w.StartPosition = 'Manual'; $w.Location = New-Object Drawing.Point -20000, -20000
    $w.Show()
    Until 'the list comes' { Get-Of '_catalog' }
    Pump
    Is 'two updates' (Status) '2 updates are ready'
    Is 'the search box does not take the keyboard' (Get-Of '_find').Focused $false
    $plugins = @(Spots | Where-Object Id -like 'p:*')
    Is 'every plugin is in the list' $plugins.Count (@($known.groups.plugins).Count + @($known.chrome.extensions).Count)
    Is 'every plugin says what it does' (@($type.GetField('_rows', $all).GetValue($w) | ForEach-Object { $e = $_.GetType().GetField('Entry').GetValue($_); $e.GetType().GetField('More').GetValue($e).Length } | Where-Object { $_ -lt 3 }).Count) 0
    Shot 'all'

    $first = $plugins[0].Id; $high = Get-Of '_high'
    Click $first; Until 'a click folds a plugin open' { (Fold $first) -eq 1 } 2000
    Shot 'open'
    Is 'and the list gets longer' ((Get-Of '_high') -gt $high) $true
    Click ($first -replace '^p:', 'n:'); Until 'its last changes fold open' { (Fold ($first -replace '^p:', 'n:')) -eq 1 } 2000
    Shot 'news'
    Click 'fold'; Until 'everything folds closed' { @((Get-Of '_fold').Values | Where-Object { $_ -ne 0 }).Count -eq 0 } 2000
    Is 'only the groups are left' (@(Spots | Where-Object Id -like 'p:*').Count) 0
    Shot 'closed'
    Click 'fold'; Until 'and the groups open again' { @(Spots | Where-Object Id -like 'p:*').Count -eq $plugins.Count } 2000; Pump 500

    Is 'every plugin says what it is for, when to skip it and how to start' (@(Get-Of '_rows' | ForEach-Object { $e = $_.GetType().GetField('Entry').GetValue($_); foreach ($n in 'Use', 'Skip', 'First') { if (-not $e.GetType().GetField($n).GetValue($e)) { 1 } } }).Count) 0
    if (-not (Fold 'g:start')) { Click 'g:start' }; Until 'where to start folds open' { (Fold 'g:start') -eq 1 } 2000; Pump; Shot 'start'
    Click 'to:Gaming on your PC:com.stan.discord'; Until 'a name there goes to that plugin' { (Fold 'p:com.stan.discord') -eq 1 } 3000; Pump 900
    $s = Spot 'p:com.stan.discord'; Is 'which is then at the top of the list' ([Math]::Abs($s.Box.Y - $type.GetProperty('ListBox', $all).GetValue($w).Y) -le 2) $true; Shot 'goto'
    Pump 200
    Is 'the rest is closed at first' @(Spots | Where-Object { $_.Id -match '^[dfktn]:' -and (Fold $_.Id) -ne 0 }).Count 0
    Click 't:com.stan.discord'; Until 'what goes with it folds open' { (Fold 't:com.stan.discord') -eq 1 } 2000; Pump; Shot 'goes'
    Click 'also:com.stan.discord:com.stan.setup'; Is 'one ticked' (Spot 'with:com.stan.discord').Name 'Install Setup'
    Click 'also:com.stan.discord:com.stan.setup'; Is 'none ticked: choose them all' ((Spot 'with:com.stan.discord').Name -like 'Choose all *') $true; Click 'with:com.stan.discord'; Is 'then install them together' ((Spot 'with:com.stan.discord').Name -like 'Install these *') $true
    Is 'what goes with it can be clicked' (@(Spots | Where-Object Id -like 'to:com.stan.discord:*').Count -ge 2) $true
    Click 'fold'; Pump 500; Click 'fold'; Pump 500; Run 'ScrollTo' @([single]0, $false); Pump 100

    [void](Spots)
    Run 'OnMouseWheel' @(, (New-Object Windows.Forms.MouseEventArgs 'None', 0, 100, 400, -1200))
    Until 'the wheel scrolls' { (Get-Of '_scroll') -gt 300 } 3000
    Press 'Control, F'; (Get-Of '_find').Text = 'brightness hue'; Pump
    Is 'search, from the top' ((Get-Of '_scroll')) 0
    Is 'search finds it' ((Spots | Where-Object Id -like 'p:*').Id -join ' ') 'p:com.stan.hue'
    (Get-Of '_find').Text = 'zzz'; Pump; Is 'nothing found' (@(Spots | Where-Object Id -like 'p:*').Count) 0; Shot 'nothing'
    Press 'Escape'; Is 'Esc clears it' (Get-Of '_find').Text ''
    Click 'tab:have'; Is 'what is installed' (@(Spots | Where-Object Id -like 'p:*').Count) 3
    Click 'tab:updates'; Is 'what has an update' (@(Spots | Where-Object Id -like 'p:*').Count) 2
    Shot 'updates'

    Press 'Tab'; Is 'Tab goes on from the tab that was clicked' (Get-Of '_focus') 'fold'
    for ($i = 0; $i -lt 2; $i++) { Press 'Tab' }
    Is 'past the search box to the first plugin' ((Get-Of '_focus') -like 'p:*') $true
    Press 'Enter'; Until 'Enter folds it open' { (Fold (Get-Of '_focus')) -eq 1 } 2000
    $read = $w.AccessibilityObject
    Is 'a screen reader hears the names' (@(0..($read.GetChildCount() - 1) | ForEach-Object { $read.GetChild($_).Name } | Where-Object { -not $_ }).Count) 0

    Click 'foot'; Until 'Update all starts' { Get-Of '_busy' } 1000
    Pump 80; Shot 'busy'
    Until 'and ends' { -not (Get-Of '_busy') } 30000
    Is 'everything is up to date' (Status) 'Everything is up to date'
    Is 'the files are new' ((Get-Content "$pc\Roaming\Elgato\StreamDeck\Plugins\com.stan.hue.sdPlugin\manifest.json" | ConvertFrom-Json).Version) (@($known.groups.plugins) | Where-Object id -eq 'com.stan.hue').version
    Shot 'done'

    # The key itself: after its update the window offers to open the new one.
    Have 'com.stan.updates' '1.0.0.0'; (Get-Of '_catalog').Look(); Pump; Is 'the key itself has an update' (Status) '1 update is ready'
    Click 'foot'; Pump 50; Until 'it updates itself' { -not (Get-Of '_busy') } 30000
    Is 'and offers the new window' (Status) 'This app has a new version'; Shot 'renew'
    $type.GetField('_old', $all).SetValue($w, $false)
    Click 'tab:all'; (Get-Of '_find').Text = 'sonos speakers rooms'; Pump; Click 'get:com.stan.sonos'
    Until 'something new folds open' { (Fold 'p:com.stan.sonos') -eq 1 } 3000; Shot 'next'
    Is 'and tells how much goes with it' ((Spot 't:com.stan.sonos').Name -like '*to choose from') $true; Click 't:com.stan.sonos'; Pump 500
    Is 'and offers it' (Spot 'with:com.stan.sonos').Name 'Install Better Spotify'
    Click 'with:com.stan.sonos'; Until 'both get installed' { -not (Get-Of '_busy') } 30000
    Is 'the one that goes with it is there' (Test-Path "$pc\Roaming\Elgato\StreamDeck\Plugins\com.stan.spotify.sdPlugin\manifest.json") $true
    (Get-Of '_find').Clear(); Pump; if (-not (Fold 'g:start')) { Click 'g:start' }; Pump 600; Click 'set:Gaming on your PC:Start with'
    Is 'a whole set at once' (Get-Of '_asked') 2; Until 'and it ends' { -not (Get-Of '_busy') } 30000
    Is 'nothing is left of that set' ([bool](Spot 'set:Gaming on your PC:Start with')) $false; Shot 'sets'
    (Get-Of '_find').Text = 'whole desk'; Pump; Click 'get:com.stan.setup'; Until 'Setup is installed' { -not (Get-Of '_busy') } 30000; Pump 500; Shot 'setup0'; Click 't:com.stan.setup'; Pump 500; Is 'Setup names every plugin that adds to it' (@(Spots | Where-Object Id -like 'to:com.stan.setup:*' | Select-Object -ExpandProperty Id -Unique).Count -ge 8) $true; Shot 'setup'; (Get-Of '_find').Clear()
    Remove-Item "$pc\confirm.txt"; Click 'tab:all'; (Get-Of '_find').Text = 'calendar'; Pump; Click 'get:com.stan.calendar'; Is 'installing starts' (Get-Of '_busy') $true; Until 'not confirmed: it goes on' { -not (Get-Of '_busy') } 10000
    Is 'and the plugin says so' (@(Get-Of '_rows' | Where-Object { $_.GetType().GetField('Entry').GetValue($_).Id -eq 'com.stan.calendar' -and $_.GetType().GetField('Bad').GetValue($_) }).Count) 1
    Shot 'wrong'; (Get-Of '_find').Clear()
    $w.ClientSize = $w.MinimumSize; Pump; Shot 'small'
    foreach ($p in @($known.groups.plugins) + @($known.chrome.extensions)) { foreach ($n in 'short', 'more', 'news', 'use', 'skip', 'first', 'goes', 'adds', 'project') { $p.PSObject.Properties.Remove($n) } }
    Text "$pc\release\plugins.json" ($known | ConvertTo-Json -Depth 8 -Compress); Click 'foot'; Until 'a list from before the descriptions' { -not (Get-Of '_loading') } 5000
    Is 'the app knows them itself' (@($type.GetField('_rows', $all).GetValue($w) | ForEach-Object { $e = $_.GetType().GetField('Entry').GetValue($_); $e.GetType().GetField('More').GetValue($e).Length } | Where-Object { $_ -lt 3 }).Count) 0
    Shot 'end'
    function Asked { (Get-Item "$pc\asked.txt").Length }
    Text "$pc\rest.txt" '60'; $n = Asked
    for ($i = 0; $i -lt 4; $i++) { Click 'foot'; $t = [Diagnostics.Stopwatch]::StartNew(); while ((Get-Of '_loading') -and $t.ElapsedMilliseconds -lt 5000) { Pump 20 } }
    Is 'clicking Check again all the time does not ask GitHub again' ((Asked) - $n) 0
    $s = Run 'Status' @(); Is 'and it says so' $s.GetType().GetField('Text').GetValue($s) 'Checked just now'
    Text "$pc\rest.txt" '0'; Text "$pc\busy.txt" '900'; $n = Asked
    for ($i = 0; $i -lt 3; $i++) { Click 'foot'; $t = [Diagnostics.Stopwatch]::StartNew(); while ((Get-Of '_loading') -and $t.ElapsedMilliseconds -lt 5000) { Pump 20 } }
    Is 'GitHub is too busy: asked once, then left alone' ((Asked) - $n) 1
    Is 'and it says until when' ((Get-Of '_problem') -like 'GitHub is busy. You can check again at *') $true
    Shot 'later'
    Remove-Item "$pc\busy.txt"; (Get-ChildItem "$pc\Local\Stream Deck Plugins\wait.txt").LastWriteTime = (Get-Date).AddMinutes(-1)
    Click 'foot'; Until 'after that time it works again' { -not (Get-Of '_loading') -and -not (Get-Of '_problem') } 5000
    Rename-Item "$pc\release\plugins.json" 'gone'; Click 'foot'; Until 'without a list' { -not (Get-Of '_loading') } 5000
    Is 'it says so, and keeps what it had' "$(Status) $(@(Spots | Where-Object Id -like 'p:*').Count -gt 0)" 'No connection with the list True'
}
finally { $w.Dispose(); Remove-Item $pc -Recurse -Force -ErrorAction SilentlyContinue }
"wrong: $script:bad"
exit $script:bad

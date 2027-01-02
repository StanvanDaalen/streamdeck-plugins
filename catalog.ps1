# The list of plugins in catalog.json, turned into what people see. Run by package.ps1; run it by itself after changing catalog.json.
#   README.md             the tables between the marks: where to start, every plugin, and which ones work together
#   docs/plugins/*.md     the top of each page, down to the mark: what it is for, when to skip it, the first step and what goes with it
#   -Out <folder>         also plugins.json, which the app and the key Plugin Updates read, and page.md, the text of the release "plugins"
#   -Files <folder>       the files of the plugins, for their size and fingerprint
#   -Extensions <folder>  the zips of the Chrome extensions that come along with a plugin
#   -Released <file>      the list of what is on GitHub now: a plugin that was not built again has its size and fingerprint from there
param([string]$Out, [string]$Files, [string]$Extensions, $ExtensionParts, [string]$Released)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$utf8 = New-Object Text.UTF8Encoding $false
$site = 'https://github.com/StanvanDaalen/streamdeck-plugins'
$chromeSite = 'https://github.com/StanvanDaalen/chrome-extensions'
$download = "$site/releases/download/plugins"
function Read-Json([string]$file) { [IO.File]::ReadAllText($file) | ConvertFrom-Json }

$catalog = Read-Json "$root\catalog.json"
$listed = @($catalog.groups | ForEach-Object { $_.plugins } | ForEach-Object { $_.project })
# A plugin that is not in the list would stay out without anyone noticing.
Get-ChildItem $root -Directory | Where-Object { (Test-Path "$($_.FullName)\sdPlugin\manifest.json") -and $_.Name -notin $listed } | ForEach-Object { throw "Not in catalog.json: $($_.Name)" }

# What a plugin is called, and where its page is.
$names = @{}; $pages = @{}
foreach ($p in $catalog.groups.plugins) {
    $names[$p.project] = (Read-Json "$root\$($p.project)\sdPlugin\manifest.json").Name; $pages[$p.project] = "$($p.file.ToLower()).md"
    foreach ($k in 'about', 'short', 'more', 'needs', 'use', 'skip', 'first') { if (-not $p.$k) { throw "catalog.json: $($p.project) has no '$k'" } }
}
# A wrong name here would send people to nothing.
foreach ($x in @($catalog.groups.plugins.goes.project) + @($catalog.groups.plugins.adds.project) + @($catalog.sets.start) + @($catalog.sets.later)) { if ($x -and -not $names[$x]) { throw "catalog.json: no plugin '$x'" } }
function Get-Links($projects, [string]$docs) { @($projects | ForEach-Object { "[$($names[$_])]($docs/$($pages[$_]))" }) -join ', ' }

# Where to start: for what you do, the plugins to take first and what you can add.
function Get-Sets([string]$docs) {
    $text = "| What you do | Start with | Add later |`n|---|---|---|`n"
    foreach ($s in $catalog.sets) { $text += "| **$($s.name)**<br>$($s.about) | $(Get-Links $s.start $docs) | $(Get-Links $s.later $docs) |`n" }
    $text
}
# The plugins that add something to this one: that is written down at the plugin that adds it.
function Get-Extras([string]$project) { foreach ($p in $catalog.groups.plugins) { foreach ($x in $p.adds) { if ($x.project -eq $project) { [pscustomobject]@{ project = $p.project; why = $x.why } } } } }
# What plugins add to each other, for each plugin that gets something; the one that gets most first.
function Get-Together([string]$docs) {
    $text = ''
    $all = @($catalog.groups.plugins | ForEach-Object { [pscustomobject]@{ project = $_.project; extras = @(Get-Extras $_.project) } } | Where-Object { $_.extras.Count } | Sort-Object { -$_.extras.Count })
    foreach ($p in $all) {
        $text += "### $($names[$p.project])`n`n$(Get-Links $p.project $docs) works by itself. Do you also use one of these? Then it can do this as well:`n`n"
        $text += (@($p.extras | ForEach-Object { "- **$(Get-Links $_.project $docs)**: $($_.why)" }) -join "`n") + "`n`n"
    }
    $text
}
# The top of the page of a plugin.
function Get-Top($p) {
    $m = Read-Json "$root\$($p.project)\sdPlugin\manifest.json"
    $text = "# $($m.Name)`n`n$($p.about)`n`n**[Install it](../../README.md#install)** $([char]0xB7) [All plugins](../../README.md#which-plugin-does-what)`n`n"
    $text += "| | |`n|---|---|`n| **What it is for** | $($p.use) |`n| **You do not need it when** | $($p.skip) |`n| **You need** | $($p.needs) |`n| **Works on** | $(Get-For $m) |`n| **Your first step** | $($p.first) |`n`n"
    $text += "**What it does**`n`n" + (@($p.more | ForEach-Object { "- $_" }) -join "`n") + "`n`n"
    $row = { "- " + (Get-Links $_.project '.').Replace('(./', '(') + ": $($_.why)" }
    $extras = @(Get-Extras $p.project)
    if ($extras) { $text += "**Do you also use one of these?** $($m.Name) works without them, but together it can do more:`n`n" + (@($extras | ForEach-Object $row) -join "`n") + "`n`n" }
    if ($p.adds) { $text += "**What it adds to your other plugins**`n`n" + (@($p.adds | ForEach-Object $row) -join "`n") + "`n`n" }
    if ($p.goes) { $text += "**Goes well with**`n`n" + (@($p.goes | ForEach-Object $row) -join "`n") + "`n`n" }
    $text + "## Everything it can do`n`n"
}

function Get-Tables([string]$docs, [string]$icons) {
    $text = New-Object Text.StringBuilder
    foreach ($g in $catalog.groups) {
        [void]$text.Append("### $($g.name)`n`n$($g.about).`n`n| | Plugin | What it does | You need | |`n|---|---|---|---|---|`n")
        foreach ($p in $g.plugins) {
            $m = Read-Json "$root\$($p.project)\sdPlugin\manifest.json"
            $page = "$docs/$($p.file.ToLower()).md"
            if (-not (Test-Path "$root\docs\plugins\$($p.file.ToLower()).md")) { throw "no page docs\plugins\$($p.file.ToLower()).md" }
            [void]$text.Append("| <img src=""$icons/$($p.file).png"" width=""48"" alt=""""> | **[$($m.Name)]($page)**<br><sub>$(Get-For $m)</sub> | $($p.about) | $($p.needs) | [Download]($download/$(Get-File $p)) |`n")
        }
        [void]$text.Append("`n")
    }
    $g = $catalog.chrome
    [void]$text.Append("### $($g.name)`n`n$($g.about).`n`n| | Extension | What it does | You need | |`n|---|---|---|---|---|`n")
    foreach ($x in $g.extensions) { [void]$text.Append("| <img src=""$icons/$($x.file).png"" width=""48"" alt=""""> | **[$($x.name)]($chromeSite/tree/main/$($x.extension))** | $($x.about) | $($x.needs) | [Download]($chromeSite/releases/latest/download/$($x.installer)) |`n") }
    $text.ToString().TrimEnd() + "`n"
}
function Get-File($p) { if ($p.project -eq 'VideoSnapKeys') { "$($p.file).exe" } else { "$($p.file).streamDeckPlugin" } }
function Get-For($m) {
    $all = @($m.Actions | ForEach-Object { if ($_.Controllers) { $_.Controllers } else { 'Keypad' } })
    (@('Keys' | Where-Object { $all -contains 'Keypad' }) + @('Dials' | Where-Object { $all -contains 'Encoder' })) -join ' and ' -replace 'and Dials', 'and dials'
}

# Puts text between the two marks of a part in a file.
function Set-Part([string]$file, [string]$part, [string]$text) {
    $was = [IO.File]::ReadAllText($file) -replace "`r`n", "`n"
    $from = "<!-- ${part}: made by catalog.ps1 from catalog.json -->"; $to = "<!-- /$part -->"
    $a = $was.IndexOf($from); $b = $was.IndexOf($to)
    if ($a -lt 0 -or $b -lt $a) { throw "the marks of $part are not in $file" }
    $new = $was.Substring(0, $a + $from.Length) + "`n`n" + $text.Trim() + "`n`n" + $was.Substring($b)
    if ($new -ne $was) { [IO.File]::WriteAllText($file, $new, $utf8) }
}
Set-Part "$root\README.md" 'start' (Get-Sets 'docs/plugins')
Set-Part "$root\README.md" 'plugins' (Get-Tables 'docs/plugins' 'docs/icons/store')
Set-Part "$root\README.md" 'together' (Get-Together 'docs/plugins')
foreach ($p in $catalog.groups.plugins) { Set-Part "$root\docs\plugins\$($p.file.ToLower()).md" 'top' (Get-Top $p) }
if (-not $Out) { return }

$tables = Get-Tables "$site/blob/main/docs/plugins" 'https://raw.githubusercontent.com/StanvanDaalen/streamdeck-plugins/main/docs/icons/store'
$page = "**Easiest: [download Stream-Deck-Plugins.exe]($site/releases/latest/download/Stream-Deck-Plugins.exe).** It shows every plugin with what it does, and installs or updates the ones you choose.`n`nOnly want one file? Click **Download** behind a plugin, double-click the file and confirm it in Stream Deck. These files are always the newest ones. You do not need the list of files at the bottom.`n`n$tables"
[IO.File]::WriteAllText("$Out\page.md", $page, $utf8)

# The last changes of each plugin, from CHANGELOG.md: newest first, in plain text and not too long.
$news = @{}
$when = (Get-Date).ToString('yyyy-MM-dd')
foreach ($line in [IO.File]::ReadAllLines("$root\CHANGELOG.md")) {
    if ($line -match '^## \S+ \((\d{4}-\d\d-\d\d)\)') { $when = $Matches[1] }
    elseif ($line -match '^- ((?:\*\*[^*]+\*\*(?:, | and )?)+): (.+)$') {
        $names = [regex]::Matches($Matches[1], '\*\*([^*]+)\*\*') | ForEach-Object { $_.Groups[1].Value }
        $text = $Matches[2] -replace '\[([^\]]+)\]\([^)]+\)', '$1' -replace '\*\*|`', ''
        $text = $text.Substring(0, 1).ToUpper() + $text.Substring(1)
        if ($text.Length -gt 170) { $cut = [regex]::Match($text, '^.{40,170}?(?=\. |: )'); $text = if ($cut.Success) { $cut.Value } else { $text.Substring(0, $text.LastIndexOf(' ', 160)) + [char]0x2026 } }
        foreach ($n in $names) { if (-not $news[$n]) { $news[$n] = New-Object Collections.ArrayList }; if ($news[$n].Count -lt 4) { [void]$news[$n].Add([ordered]@{ date = $when; text = $text }) } }
    }
}

$before = @{}; if ($Released) { foreach ($p in (Read-Json $Released).groups.plugins) { $before[$p.id] = $p } }
$groups = foreach ($g in $catalog.groups) {
    [ordered]@{
        name = $g.name
        plugins = @(foreach ($p in $g.plugins) {
            $m = Read-Json "$root\$($p.project)\sdPlugin\manifest.json"
            $file = Get-File $p
            if (Test-Path "$Files\$file") { $size = (Get-Item "$Files\$file").Length; $print = (Get-FileHash "$Files\$file" -Algorithm SHA256).Hash.ToLower() }
            elseif ($before[$m.UUID].version -eq $m.Version -and $before[$m.UUID].file -eq $file) { $size = $before[$m.UUID].size; $print = $before[$m.UUID].sha256 }
            else { throw "not built and not on GitHub: $file" }
            $one = [ordered]@{
                id = $m.UUID; name = $m.Name; version = $m.Version; about = $p.about; short = $p.short; more = @($p.more); news = @($news[$m.Name] | Where-Object { $_ }); needs = $p.needs; use = $p.use; skip = $p.skip; first = $p.first; goes = @($p.goes | ForEach-Object { [ordered]@{ project = $_.project; name = $names[$_.project]; why = $_.why } }); adds = @($p.adds | ForEach-Object { [ordered]@{ project = $_.project; name = $names[$_.project]; why = $_.why } }); project = $p.project; for = Get-For $m; guide = "$($p.file.ToLower()).md"
                file = $file; size = $size; sha256 = $print
                icon = [Convert]::ToBase64String([IO.File]::ReadAllBytes("$root\docs\icons\store\$($p.file).png"))
            }
            if ($p.extension) { $one.extension = $p.extension; $one.optional = [bool]$p.optional }
            $one
        })
    }
}
$alone = [ordered]@{
    name = $catalog.chrome.name
    extensions = @(foreach ($x in $catalog.chrome.extensions) { [ordered]@{ extension = $x.extension; name = $x.name; about = $x.about; short = $x.short; more = @($x.more); needs = $x.needs; use = $x.use; skip = $x.skip; first = $x.first; guide = "$chromeSite/tree/main/$($x.extension)"; icon = [Convert]::ToBase64String([IO.File]::ReadAllBytes("$root\docs\icons\store\$($x.file).png")) } })
}
$extra = foreach ($x in $ExtensionParts) {
    $one = [ordered]@{ id = $x.id; name = $x.name; version = $x.version; folder = $x.folder }
    if ($x.zip) { $one.zip = [Convert]::ToBase64String([IO.File]::ReadAllBytes("$Extensions\$($x.zip)")) }
    $one
}
[IO.File]::WriteAllText("$Out\plugins.json", ([ordered]@{ format = 1; sets = @($catalog.sets); groups = @($groups); chrome = $alone; extensions = @($extra) } | ConvertTo-Json -Depth 8 -Compress), $utf8)

# The list of plugins in catalog.json, turned into what people see. Run by package.ps1; run it by itself after changing catalog.json.
#   README.md             the tables between the two marks
#   -Out <folder>         also plugins.json, which the app and the key Plugin Updates read, and page.md, the text of the release "plugins"
#   -Files <folder>       the files of the plugins, for their size and fingerprint
#   -Extensions <folder>  the zips of the Chrome extensions that come along with a plugin
param([string]$Out, [string]$Files, [string]$Extensions, $ExtensionParts)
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

$readme = [IO.File]::ReadAllText("$root\README.md") -replace "`r`n", "`n"
$from = '<!-- plugins: made by catalog.ps1 from catalog.json -->'; $to = '<!-- /plugins -->'
$a = $readme.IndexOf($from); $b = $readme.IndexOf($to)
if ($a -lt 0 -or $b -lt $a) { throw 'the marks are not in README.md' }
$new = $readme.Substring(0, $a + $from.Length) + "`n`n" + (Get-Tables 'docs/plugins' 'docs/icons/store') + "`n" + $readme.Substring($b)
if ($new -ne $readme) { [IO.File]::WriteAllText("$root\README.md", $new, $utf8) }
if (-not $Out) { return }

$tables = Get-Tables "$site/blob/main/docs/plugins" 'https://raw.githubusercontent.com/StanvanDaalen/streamdeck-plugins/main/docs/icons/store'
$page = "**Easiest: [download Stream-Deck-Plugins.exe]($site/releases/latest/download/Stream-Deck-Plugins.exe).** It shows every plugin with what it does, and installs or updates the ones you choose.`n`nOnly want one file? Click **Download** behind a plugin, double-click the file and confirm it in Stream Deck. These files are always the newest ones. You do not need the list of files at the bottom.`n`n$tables"
[IO.File]::WriteAllText("$Out\page.md", $page, $utf8)

$groups = foreach ($g in $catalog.groups) {
    [ordered]@{
        name = $g.name
        plugins = @(foreach ($p in $g.plugins) {
            $m = Read-Json "$root\$($p.project)\sdPlugin\manifest.json"
            $file = Get-File $p
            $one = [ordered]@{
                id = $m.UUID; name = $m.Name; version = $m.Version; about = $p.about; needs = $p.needs; for = Get-For $m; guide = "$($p.file.ToLower()).md"
                file = $file; size = (Get-Item "$Files\$file").Length; sha256 = (Get-FileHash "$Files\$file" -Algorithm SHA256).Hash.ToLower()
                icon = [Convert]::ToBase64String([IO.File]::ReadAllBytes("$root\docs\icons\store\$($p.file).png"))
            }
            if ($p.extension) { $one.extension = $p.extension; $one.optional = [bool]$p.optional }
            $one
        })
    }
}
$alone = [ordered]@{
    name = $catalog.chrome.name
    extensions = @(foreach ($x in $catalog.chrome.extensions) { [ordered]@{ extension = $x.extension; name = $x.name; about = $x.about; needs = $x.needs; guide = "$chromeSite/tree/main/$($x.extension)"; icon = [Convert]::ToBase64String([IO.File]::ReadAllBytes("$root\docs\icons\store\$($x.file).png")) } })
}
$extra = foreach ($x in $ExtensionParts) {
    $one = [ordered]@{ id = $x.id; name = $x.name; version = $x.version; folder = $x.folder }
    if ($x.zip) { $one.zip = [Convert]::ToBase64String([IO.File]::ReadAllBytes("$Extensions\$($x.zip)")) }
    $one
}
[IO.File]::WriteAllText("$Out\plugins.json", ([ordered]@{ format = 1; groups = @($groups); chrome = $alone; extensions = @($extra) } | ConvertTo-Json -Depth 8 -Compress), $utf8)

# Commits any plugin changes, pushes them and publishes new installers as a GitHub release.
# Every install.ps1 calls this, so an installed update also reaches GitHub. Does nothing without changes.
# The release notes come from "Unreleased" in CHANGELOG.md (New / Improved / Fixed); that part then
# moves under the new version number. Without changelog lines, -Message is used as the notes.
# Two places on GitHub:
#   the newest release   only Stream-Deck-Plugins.exe, with what is new. That app installs and updates everything.
#   the release "plugins"   one file for each plugin, always the newest. Only plugins with a new version in their manifest are replaced.
# The Chrome extensions go to their own repository, chrome-extensions, when one of them has a new version.
param([string]$Message = 'Plugins updated', [switch]$All)

# Git writes harmless notices to stderr; failures are caught through exit codes below.
$ErrorActionPreference = 'Continue'
$root = $PSScriptRoot
$gh = 'C:\Program Files\GitHub CLI\gh.exe'
if (-not (Test-Path $gh)) { $gh = (Get-Command gh -ErrorAction SilentlyContinue).Source }
if (-not $gh) { Write-Warning 'GitHub CLI not found, nothing published.'; exit 0 }

$repo = 'StanvanDaalen/streamdeck-plugins'
$unreleasedHeading = '## Unreleased'
$emptyUnreleased = "$unreleasedHeading`n`n### New`n`n### Improved`n`n### Fixed`n"

# Takes the unreleased changelog lines, puts them under the new version and returns them as release notes.
function Move-Changelog([string]$path, [string]$version) {
    if (-not (Test-Path $path)) { return $null }
    $text = [IO.File]::ReadAllText($path) -replace "`r`n", "`n"
    $start = $text.IndexOf($unreleasedHeading)
    if ($start -lt 0) { return $null }
    $bodyStart = $start + $unreleasedHeading.Length
    $next = $text.IndexOf("`n## ", $bodyStart)
    if ($next -lt 0) { $next = $text.Length }
    $body = $text.Substring($bodyStart, $next - $bodyStart).Trim()
    if ($body -notmatch '(?m)^- ') { return $null }

    # Groups without lines are left out of the release.
    # The last group has no line break after it (the body is trimmed), so the break is optional.
    $body = [regex]::Replace($body, '(?m)^### [^\n]+\n*(?=### |\z)', '').Trim()
    $date = Get-Date -Format 'yyyy-MM-dd'
    $released = "$emptyUnreleased`n## $version ($date)`n`n$body`n"
    $text = $text.Substring(0, $start) + $released + $text.Substring($next).TrimStart("`n").Insert(0, "`n")
    [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding $false))
    return $body
}

# The list of plugins that are on GitHub now, without those whose file is missing. Nothing when it cannot be read: then everything is built.
function Get-Released {
    $files = @(& $gh release view plugins -R $repo --json assets --jq '.assets[].name')
    if ($LASTEXITCODE -ne 0 -or $files -notcontains 'plugins.json') { return '' }
    $old = Join-Path $env:TEMP 'streamdeck-live'
    & $gh release download plugins -R $repo -p plugins.json -D $old --clobber
    if ($LASTEXITCODE -ne 0) { return '' }
    $list = [IO.File]::ReadAllText("$old\plugins.json") | ConvertFrom-Json
    foreach ($g in $list.groups) { $g.plugins = @($g.plugins | Where-Object { $_.file -in $files }) }
    [IO.File]::WriteAllText("$old\released.json", ($list | ConvertTo-Json -Depth 8 -Compress), (New-Object Text.UTF8Encoding $false))
    "$old\released.json"
}

# Puts the plugins with a new version in the release "plugins", and the list that the app reads last: it never names a file that is not there yet.
function Publish-Plugins {
    $dist = "$root\dist\plugins"
    $new = [IO.File]::ReadAllText("$dist\plugins.json") | ConvertFrom-Json
    $live = @{}
    $there = @(& $gh release view plugins -R $repo --json assets --jq '.assets[].name')
    $exists = $LASTEXITCODE -eq 0
    if ($there -contains 'plugins.json') {
        $old = Join-Path $env:TEMP 'streamdeck-live'
        & $gh release download plugins -R $repo -p plugins.json -D $old --clobber
        if ($LASTEXITCODE -ne 0) { throw 'the list on GitHub cannot be read' }
        foreach ($p in ([IO.File]::ReadAllText("$old\plugins.json") | ConvertFrom-Json).groups.plugins) { $live[$p.id] = $p }
    }
    $send = @()
    foreach ($p in $new.groups.plugins) {
        $was = $live[$p.id]
        if ($was -and $was.version -eq $p.version -and $was.file -eq $p.file -and $there -contains $p.file) {
            # Every build has another fingerprint. The same version keeps the file that is there.
            $p.sha256 = $was.sha256; $p.size = $was.size
        }
        else { $send += "$dist\$($p.file)"; Write-Host "  $($p.name) $($p.version)" }
    }
    [IO.File]::WriteAllText("$dist\plugins.json", ($new | ConvertTo-Json -Depth 8 -Compress), (New-Object Text.UTF8Encoding $false))
    $title = 'All plugins, one by one'
    if (-not $exists) {
        & $gh release create plugins -R $repo --title $title --notes-file "$root\dist\page.md" --latest=false
        if ($LASTEXITCODE -ne 0) { throw 'making the release "plugins" failed' }
    }
    foreach ($f in $send) {
        & $gh release upload plugins $f -R $repo --clobber
        if ($LASTEXITCODE -ne 0) { throw "upload failed: $f" }
    }
    & $gh release upload plugins "$dist\plugins.json" -R $repo --clobber
    if ($LASTEXITCODE -ne 0) { throw 'upload failed: plugins.json' }
    & $gh release edit plugins -R $repo --title $title --notes-file "$root\dist\page.md" --latest=false | Out-Null
    # Files of plugins that are gone or have another name.
    foreach ($name in $there) { if ($name -ne 'plugins.json' -and $name -notin $new.groups.plugins.file) { & $gh release delete-asset plugins $name -R $repo --yes } }
}

# A plugin that changed but has the same version would never reach anyone: the app compares versions.
function Test-Versions([string]$since) {
    foreach ($p in ([IO.File]::ReadAllText("$root\catalog.json") | ConvertFrom-Json).groups.plugins) {
        $changed = @(git diff --cached --name-only $since -- $p.project | Where-Object { $_ -notmatch '/tests/|\.md$|install\.ps1$' })
        if (-not $changed) { continue }
        $was = (git show "${since}:$($p.project)/sdPlugin/manifest.json" 2>$null) -join "`n"
        if (-not $was) { continue } # new
        $now = [IO.File]::ReadAllText("$root\$($p.project)\sdPlugin\manifest.json") | ConvertFrom-Json
        if (($was.TrimStart([char]0xFEFF) | ConvertFrom-Json).Version -eq $now.Version) { Write-Warning "$($now.Name) changed but is still $($now.Version): raise the version in its manifest, or nobody gets it." }
    }
}

Push-Location $root
try {
    & "$root\catalog.ps1" # the tables in README.md
    git fetch -q --tags
    git -c core.safecrlf=false add -A
    git diff --cached --quiet
    if ($LASTEXITCODE -eq 0) { Write-Output 'No changes to publish.'; exit 0 }

    $latest = & $gh release view --json tagName --jq .tagName
    $parts = ($latest -replace '^v', '') -split '\.'
    $version = "$($parts[0]).$($parts[1]).$([int]$parts[2] + 1)"
    $tag = "v$version"

    Test-Versions $latest
    $notes = Move-Changelog "$root\CHANGELOG.md" $version
    if (-not $notes) { $notes = $Message }
    git -c core.safecrlf=false add -A

    $msgFile = Join-Path $env:TEMP 'streamdeck-commit.txt'
    [IO.File]::WriteAllText($msgFile, "$Message`n`nCo-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>`n")
    git commit -q -F $msgFile
    if ($LASTEXITCODE -ne 0) { throw 'commit failed' }
    git push -q
    if ($LASTEXITCODE -ne 0) { throw 'push failed' }

    # Only what has a new version is built; -All builds everything.
    $released = if ($All) { '' } else { Get-Released }
    if ($released) { powershell -NoProfile -ExecutionPolicy Bypass -File "$root\package.ps1" -Released $released }
    else { powershell -NoProfile -ExecutionPolicy Bypass -File "$root\package.ps1" }
    if ($LASTEXITCODE -ne 0) { throw 'building packages failed' }

    Publish-Plugins

    $notes += "`n`n---`n`n**Install or update:** download **Stream-Deck-Plugins.exe** below and open it. Choose what you want; it shows what each plugin does and what has an update. With the key **Plugin Updates** you do the same from your Stream Deck.`n`n[All plugins and what they do](https://github.com/$repo#which-plugin-does-what) $([char]0xB7) [One plugin as a single file](https://github.com/$repo/releases/tag/plugins)"
    $notesFile = Join-Path $env:TEMP 'streamdeck-release-notes.md'
    [IO.File]::WriteAllText($notesFile, $notes, (New-Object Text.UTF8Encoding $false))
    & $gh release create $tag "$root\dist\Stream-Deck-Plugins.exe" --title "Stream Deck plugins $version" --notes-file $notesFile --latest
    if ($LASTEXITCODE -ne 0) { throw 'release failed' }
    Write-Output "Published: $tag"
    & "$root\publish-extensions.ps1"
}
catch { Write-Warning "Publishing failed: $_" }
finally { Pop-Location }

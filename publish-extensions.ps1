# Publishes dist\extensions to github.com/StanvanDaalen/chrome-extensions, after package.ps1. Run by publish.ps1.
# Commits the extensions that package.ps1 copied into the checkout, and makes a release when versions.json changed.
# -DryRun: says what it would do, and changes nothing.
param([string]$Extensions = "$PSScriptRoot\out\chrome-extensions", [string]$Repo = 'StanvanDaalen/chrome-extensions', [switch]$DryRun)
$ErrorActionPreference = 'Continue' # Git writes harmless notices to stderr
$gh = 'C:\Program Files\GitHub CLI\gh.exe'
if (-not (Test-Path $gh)) { $gh = (Get-Command gh -ErrorAction SilentlyContinue).Source }

function Read-Versions([string]$json) { $all = [ordered]@{}; if ($json) { ($json | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $all[$_.Name] = $_.Value } }; $all }

Push-Location $Extensions
try {
    $latest = & $gh release view -R $repo --json tagName --jq .tagName
    if ($LASTEXITCODE -ne 0) { throw 'the releases of chrome-extensions cannot be read' }
    # Compared with the release, not with the last commit: a release that failed is made the next time.
    $old = Read-Versions ((git show "${latest}:versions.json" 2>$null) -join "`n")
    $new = Read-Versions ([IO.File]::ReadAllText((Resolve-Path versions.json).Path))
    $notes = @($new.Keys | Where-Object { $old[$_] -ne $new[$_] } | ForEach-Object { "- **$_** $($new[$_])" + $(if ($old[$_]) { " (was $($old[$_]))" }) })

    git -c core.safecrlf=false add -A
    git diff --cached --quiet
    $changed = $LASTEXITCODE -ne 0
    if (-not $changed -and -not $notes) { Write-Output 'Chrome extensions: nothing new.'; return }

    # The releases up to 1.2.1 were of Volume Booster alone.
    $parts = ($latest -replace '^v', '') -split '\.'
    $version = if ([int]$parts[0] -lt 2) { '2.0.0' } else { "$($parts[0]).$($parts[1]).$([int]$parts[2] + 1)" }
    if ($DryRun) {
        Write-Output "Would commit: $changed"; git diff --cached --stat
        if ($notes) { Write-Output "Would release v$version with:"; $notes; Get-ChildItem "$PSScriptRoot\dist\extensions" -File | ForEach-Object Name }
        git reset -q
        return
    }
    if ($changed) {
        $title = if ($notes) { 'Extensions updated: ' + (($notes -replace '\*\*|^- |\(was.*', '' | ForEach-Object Trim) -join ', ') } else { 'Extensions updated' }
        $file = Join-Path $env:TEMP 'chrome-extensions-commit.txt'
        [IO.File]::WriteAllText($file, "$title`n`nCo-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>`n")
        # The checkout is new each time: commit as the same person as in this repository.
        git -c "user.name=$(git -C $PSScriptRoot config user.name)" -c "user.email=$(git -C $PSScriptRoot config user.email)" commit -q -F $file
        if ($LASTEXITCODE -ne 0) { throw 'commit failed' }
    }
    git push -q origin HEAD:main
    if ($LASTEXITCODE -ne 0) { throw 'push failed' }
    if (-not $notes) { return }
    $file = Join-Path $env:TEMP 'chrome-extensions-notes.md'
    [IO.File]::WriteAllText($file, ($notes -join "`n") + "`n", (New-Object Text.UTF8Encoding $false))
    $assets = Get-ChildItem "$PSScriptRoot\dist\extensions" -File | ForEach-Object FullName
    & $gh release create "v$version" @assets -R $repo --title "Chrome extensions $version" --notes-file $file --latest
    if ($LASTEXITCODE -ne 0) { throw 'release failed' }
    Write-Output "Published: chrome-extensions v$version"
}
catch { Write-Warning "Publishing the Chrome extensions failed: $_" }
finally { Pop-Location }

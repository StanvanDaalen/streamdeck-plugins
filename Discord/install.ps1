# Builds the Discord Control plugin and installs it into Stream Deck on this PC.
# Use -Publish to also put the update on GitHub through publish.ps1.
param([string]$Message = 'Discord Control updated', [switch]$Publish)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$target = "$env:APPDATA\Elgato\StreamDeck\Plugins\com.stan.discord.sdPlugin"

dotnet build "$root\Discord.csproj" -c Release -o "$root\out" -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

$running = Get-Process StreamDeck -ErrorAction SilentlyContinue
$exe = if ($running) { $running[0].Path } else { 'C:\Program Files\Elgato\StreamDeck\StreamDeck.exe' }
if ($running) { $running | Stop-Process -Force; Start-Sleep -Seconds 3 }
Get-Process DiscordControl -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$target\*" } | Stop-Process -Force

if (Test-Path $target) { Remove-Item $target -Recurse -Force }
New-Item -ItemType Directory -Force "$target\bin" | Out-Null
Copy-Item "$root\sdPlugin\*" $target -Recurse -Force
Copy-Item "$root\out\*" "$target\bin" -Recurse -Force
# Discord's own logo from the Discord on this PC, in the installed copy only (the repo and the releases have a chat icon).
Start-Process "$root\out\DiscordControl.exe" -ArgumentList '--brand', "`"$target\images`"" -Wait

# Started through Explorer so Stream Deck never inherits the environment of whatever ran this script
# (a Store app such as Claude would otherwise redirect %APPDATA% for it).
Start-Process explorer.exe -ArgumentList "`"$exe`""
Write-Output 'Stream Deck restarted.'
if ($Publish) { & "$root\..\publish.ps1" -Message $Message }

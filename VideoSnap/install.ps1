# Bouwt het hulpprogramma en meldt het aan bij Chrome. Uitvoeren in een gewone PowerShell. Weer weghalen: -Remove
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
$key = 'HKCU:\Software\Google\Chrome\NativeMessagingHosts\nl.stan.sidevideo'
if ($Remove) {
    if (Test-Path $key) { Remove-Item $key }
    Write-Output 'Hulpprogramma afgemeld. Verwijder de extensie zelf in chrome://extensions.'
    return
}

# Elke versie krijgt een eigen map: video's die nu lopen houden hun eigen hulpprogramma en gaan gewoon door.
$root = Join-Path $PSScriptRoot 'app'
$app = Join-Path $root (Get-Date -Format 'yyyyMMdd-HHmmss')
dotnet publish "$PSScriptRoot\host\host.csproj" -c Release -o $app -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'Bouwen mislukt.' }

$id = (Get-Content "$PSScriptRoot\extension-id.txt" -Raw).Trim()
$json = @{
    name = 'nl.stan.sidevideo'; description = 'Video Snap'; type = 'stdio'
    path = "$app\SideVideoHost.exe"; allowed_origins = @("chrome-extension://$id/")
} | ConvertTo-Json
[IO.File]::WriteAllText("$root\nl.stan.sidevideo.json", $json) # zonder BOM, anders leest Chrome het niet
New-Item $key -Force | Out-Null
Set-Item $key "$root\nl.stan.sidevideo.json"
# Oude versies weg, maar alleen als er geen enkele meer loopt.
if (-not (Get-Process SideVideoHost -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root\*" })) {
    Get-ChildItem $root | Where-Object { $_.FullName -ne $app -and $_.Name -ne 'nl.stan.sidevideo.json' } | Remove-Item -Recurse -Force
}
Write-Output 'Klaar. Laad nu de extensie: chrome://extensions, Ontwikkelaarsmodus aan, Uitgepakte extensie laden, en kies:'
Write-Output "$PSScriptRoot\extension"

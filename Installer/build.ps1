# Makes one installer, for one plugin or extension, with everything it installs inside. Run by package.ps1.
#   -Info   what the window shows: title, parts (id = a plugin, folder = an extension under %LOCALAPPDATA%) and after
#   -Files  the files that the parts name
param([Parameter(Mandatory)][string]$Out, [Parameter(Mandatory)]$Info, [Parameter(Mandatory)][string[]]$Files)
$ErrorActionPreference = 'Stop'
$name = [IO.Path]::GetFileNameWithoutExtension($Out)
$work = Join-Path ([IO.Path]::GetTempPath()) ('installer-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory "$work\files" | Out-Null
try {
    Copy-Item $Files "$work\files"
    [IO.File]::WriteAllText("$work\files\info.json", ($Info | ConvertTo-Json -Depth 5))
    dotnet build "$PSScriptRoot\Installer.csproj" -c Release -t:Rebuild -v q --nologo -clp:ErrorsOnly "-p:Installer=$name" "-p:Files=$work\files" -o "$work\out" | Where-Object { $_ -match '(error|warning) (CS|MSB|NETSDK)' }
    if ($LASTEXITCODE -ne 0) { throw "installer failed: $name" }
    Copy-Item "$work\out\$name.exe" $Out -Force
}
finally { Remove-Item $work -Recurse -Force }

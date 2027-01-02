# Makes the installer for other people: one program with the Chrome extension, the helper and the Stream Deck keys. Run by package.ps1.
param([Parameter(Mandatory)][string]$Keys, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$work = Join-Path ([IO.Path]::GetTempPath()) ('videosnap-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
try {
    Compress-Archive "$PSScriptRoot\extension\*" "$work\extension.zip"
    dotnet publish "$PSScriptRoot\host\host.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none "-p:ExtensionZip=$work\extension.zip" -o "$work\out" -v q --nologo -clp:ErrorsOnly
    if ($LASTEXITCODE -ne 0) { throw 'Video Snap installer failed' }
    # The keys go behind the end of the program, then their length and a mark: see Keys in Setup.cs.
    $plugin = [IO.File]::ReadAllBytes((Resolve-Path $Keys).Path)
    $file = New-Object IO.FileStream "$work\out\SideVideoHost.exe", 'Append'
    try { foreach ($part in $plugin, [BitConverter]::GetBytes([long]$plugin.Length), [Text.Encoding]::ASCII.GetBytes('VideoSnapKeys1')) { $file.Write($part, 0, $part.Length) } }
    finally { $file.Dispose() }
    Copy-Item "$work\out\SideVideoHost.exe" $Out -Force
}
finally { Remove-Item $work -Recurse -Force }

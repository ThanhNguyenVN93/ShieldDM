param(
    [string]$SignPfxPath = "",
    [string]$SignPfxPassword = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist\ShieldDM"

[xml]$csprojXml = Get-Content -Raw (Join-Path $root "src\ShieldDM\ShieldDM.csproj")
$version = $csprojXml.Project.PropertyGroup.Version | Select-Object -First 1
Write-Host "Packaging ShieldDM.csproj Version: $version"

if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
New-Item -ItemType Directory -Path $dist | Out-Null

Write-Host "Publishing ShieldDM (Release, win-x64, standard multi-file to avoid SingleFile AV heuristics)..."
dotnet publish (Join-Path $root "src\ShieldDM\ShieldDM.csproj") -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -o $dist --disable-build-servers

Write-Host "Publishing ShieldDM.NativeHost (Release, win-x64, standard multi-file)..."
dotnet publish (Join-Path $root "src\ShieldDM.NativeHost\ShieldDM.NativeHost.csproj") -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -o $dist --disable-build-servers

# Remove debug symbols from release distribution
Get-ChildItem $dist -Filter "*.pdb" -Recurse | Remove-Item -Force

Write-Host "Copying Browser Extension..."
Copy-Item -Recurse -Force (Join-Path $root "src\ShieldDM.Extension") (Join-Path $dist "Extension")

# Optional Authenticode signing when a PFX certificate is supplied
if (-not [string]::IsNullOrWhiteSpace($SignPfxPath) -and (Test-Path $SignPfxPath)) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($signtool) {
        Write-Host "Signing binaries with $($signtool.FullName)..."
        $targets = @(
            (Join-Path $dist "ShieldDM.exe"),
            (Join-Path $dist "ShieldDM.dll"),
            (Join-Path $dist "ShieldDM.NativeHost.exe"),
            (Join-Path $dist "ShieldDM.NativeHost.dll")
        ) | Where-Object { Test-Path $_ }
        foreach ($t in $targets) {
            & $signtool.FullName sign /f $SignPfxPath /p $SignPfxPassword /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $t
        }
    } else {
        Write-Warning "signtool.exe not found; skipping Authenticode signing."
    }
}

Write-Host "Generating CHECKSUMS.sha256.txt..."
$checksumFile = Join-Path $dist "CHECKSUMS.sha256.txt"
Get-ChildItem $dist -File | Where-Object { $_.Extension -in ".exe", ".dll" } | ForEach-Object {
    $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($_.Name)"
} | Set-Content -Path $checksumFile -Encoding UTF8

Write-Host "Release package ready at: $dist"

Write-Host "Building Portable ZIP package..."
$portableZip = Join-Path $root "dist\ShieldDM-Portable-$version.zip"
$stage = Join-Path $root "dist\_portable_stage"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
if (Test-Path $portableZip) { Remove-Item -Force $portableZip }

Copy-Item -Recurse -Force $dist $stage
Set-Content -Path (Join-Path $stage ".portable") -Value "ShieldDM Portable Mode Marker" -Encoding UTF8

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $portableZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item -Recurse -Force $stage
$zipHash = (Get-FileHash $portableZip -Algorithm SHA256).Hash.ToLowerInvariant()
Add-Content -Path $checksumFile -Value "$zipHash  $(Split-Path -Leaf $portableZip)" -Encoding UTF8
Write-Host "Portable ZIP ready at: $portableZip"

# Build Inno Setup 6 installer if ISCC.exe is available
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "${env:LOCALAPPDATA}\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if ($iscc) {
    Write-Host "Compiling Inno Setup installer..."
    & $iscc (Join-Path $root "ShieldDM-Setup.iss")
    $setupExe = Join-Path $root "dist\Installer\ShieldDM-Setup-$version.exe"
    if (-not [string]::IsNullOrWhiteSpace($SignPfxPath) -and (Test-Path $SignPfxPath) -and $signtool -and (Test-Path $setupExe)) {
        & $signtool.FullName sign /f $SignPfxPath /p $SignPfxPassword /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $setupExe
    }
    Write-Host "Installer ready at: $setupExe"
} else {
    Write-Host "Inno Setup 6 (ISCC.exe) not found; skipping installer build."
}

param(
    [string]$Version = "0.4.22",
    [string]$BepInExDir = ""
)

$ErrorActionPreference = "Stop"

$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo "src\SkinFix\SkinFix.csproj"
if (!(Test-Path -LiteralPath $project)) {
    throw "Project not found: $project"
}

$buildArgs = @("build", $project, "-c", "Release")
if (![string]::IsNullOrWhiteSpace($BepInExDir)) {
    $buildArgs += "-p:BepInExDir=$BepInExDir"
}

& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE"
}

$dll = Join-Path $repo "src\SkinFix\bin\Release\net6.0\SkinFix.dll"
if (!(Test-Path -LiteralPath $dll)) {
    throw "Build output not found: $dll"
}

$dist = Join-Path $repo "dist"
$stage = Join-Path $dist "stage"
$zip = Join-Path $dist "SkinFix-v$Version.zip"
$hashFile = "$zip.sha256"

if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
if (Test-Path -LiteralPath $hashFile) { Remove-Item -LiteralPath $hashFile -Force }

$pluginDir = Join-Path $stage "BepInEx\plugins"
New-Item -ItemType Directory -Force -Path $pluginDir | Out-Null
Copy-Item -LiteralPath $dll -Destination (Join-Path $pluginDir "SkinFix.dll") -Force
Copy-Item -LiteralPath (Join-Path $repo "README.md") -Destination (Join-Path $stage "README.md") -Force
Copy-Item -LiteralPath (Join-Path $repo "LICENSE") -Destination (Join-Path $stage "LICENSE") -Force

Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip -CompressionLevel Optimal
Remove-Item -LiteralPath $stage -Recurse -Force

$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
"$hash  SkinFix-v$Version.zip" | Set-Content -LiteralPath $hashFile -Encoding ASCII

Write-Host "Created: $zip"
Write-Host "SHA-256: $hash"
Write-Host "Hash file: $hashFile"

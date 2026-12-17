<#
  Builds the zip that people download: the app with everything it needs, so .NET doesn't have to be installed.
  GitHub runs this for every release (see .github/workflows/release.yml).
#>
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string]$Version,
    [string]$Output
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (-not $Output) { $Output = Join-Path $root 'artifacts' }

$name = "VibepaperEngine-$Version-win-x64"
$folder = Join-Path $Output $name
$zip = Join-Path $Output "$name.zip"
if (Test-Path $folder) { Remove-Item $folder -Recurse }
if (Test-Path $zip) { Remove-Item $zip }

dotnet publish "$root\src\LiveWallpaper.App\LiveWallpaper.App.csproj" `
    --configuration Release --runtime win-x64 --self-contained true --output $folder `
    -p:PublishSingleFile=true -p:DebugType=none -p:Version=$Version -nologo
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

Remove-Item "$folder\Microsoft.Web.WebView2.*.xml" # documentation for programmers
Copy-Item "$root\LICENSE" "$folder\LICENSE.txt"
Copy-Item "$PSScriptRoot\licenses" "$folder\licenses" -Recurse

# Catch a broken package here, not on someone else's PC.
foreach ($needed in 'VibepaperEngine.exe', 'libvlc\win-x64\libvlc.dll', 'Templates\_shared\vibepaper.js', 'Templates\Particles\index.html') {
    if (-not (Test-Path (Join-Path $folder $needed))) { throw "$needed is missing from the package." }
}

Compress-Archive -Path $folder -DestinationPath $zip
Write-Host "Created $zip ($([math]::Round((Get-Item $zip).Length / 1MB)) MB)"

param(
    [Parameter(Mandatory = $false)]
    [string]$Version,

    [Parameter(Mandatory = $false)]
    [string]$CertificatePath,

    [Parameter(Mandatory = $false)]
    [string]$CertificatePassword
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$sourceVersion = (Get-Content -LiteralPath (Join-Path $root "VERSION") -Raw).Trim()
if ([string]::IsNullOrWhiteSpace($Version)) { $Version = $sourceVersion }
if ($Version -ne $sourceVersion) { throw "Package version must match VERSION ($sourceVersion)." }
$publishDirectory = Join-Path $root "artifacts\publish"
$releaseDirectory = Join-Path $root "artifacts\release"
$toolDirectory = Join-Path $root ".tools"

& (Join-Path $root 'tests/Test-ReleaseInstallerName.ps1')

dotnet restore (Join-Path $root "Kritzel.slnx")
if ($LASTEXITCODE -ne 0) { throw "Could not restore the Windows solution." }
dotnet test (Join-Path $root "tests\Kritzel.Core.Tests\Kritzel.Core.Tests.csproj") --configuration Release --no-restore
if ($LASTEXITCODE -ne 0) { throw "Core tests failed." }
dotnet test (Join-Path $root "tests\Kritzel.Live.Tests\Kritzel.Live.Tests.csproj") --configuration Release --no-restore
if ($LASTEXITCODE -ne 0) { throw "Windows live tests failed." }
dotnet publish (Join-Path $root "src\Kritzel.App\Kritzel.App.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --property:Version=$Version `
    --output $publishDirectory
if ($LASTEXITCODE -ne 0) { throw "Could not publish the Windows app." }
& (Join-Path $PSScriptRoot "Build-LocalRuntime.ps1") -PublishDirectory $publishDirectory
& (Join-Path $PSScriptRoot "Build-LiveRuntime.ps1") -PublishDirectory $publishDirectory

# Compilers write source paths into what they build. An installer for everybody
# must not carry the name of the person who built it.
$named = Get-ChildItem $publishDirectory -Recurse -File -Include *.dll, *.exe, *.pdb | Where-Object {
    $bytes = [IO.File]::ReadAllBytes($_.FullName)
    [Text.Encoding]::Latin1.GetString($bytes).Contains("\Users\$env:USERNAME\", 'OrdinalIgnoreCase') -or
    [Text.Encoding]::Unicode.GetString($bytes).Contains("\Users\$env:USERNAME\", 'OrdinalIgnoreCase')
}
if ($named) { throw "These files name the person who built them: $($named.Name -join ', ')" }

if (-not (Test-Path (Join-Path $toolDirectory "vpk.exe"))) {
    dotnet tool install --tool-path $toolDirectory vpk --version 1.2.0
}

$arguments = @(
    "pack",
    "--packId", "kritzel",
    "--packVersion", $Version,
    "--packDir", $publishDirectory,
    "--mainExe", "kritzel.exe",
    "--packTitle", "kritzel",
    "--packAuthors", "kritzel",
    "--icon", (Join-Path $root "src\Kritzel.App\Assets\kritzel.ico"),
    "--channel", "stable",
    "--runtime", "win-x64",
    "--outputDir", $releaseDirectory
)

if ($CertificatePath) {
    $fullCertificatePath = (Resolve-Path $CertificatePath).Path
    $arguments += @(
        "--signParams",
        "/td sha256 /fd sha256 /f `"$fullCertificatePath`" /p `"$CertificatePassword`" /tr http://timestamp.digicert.com"
    )
}

& (Join-Path $toolDirectory "vpk.exe") @arguments
if ($LASTEXITCODE -ne 0) { throw "Could not package the Windows installer." }
$installerPath = & (Join-Path $PSScriptRoot 'Set-ReleaseInstallerName.ps1') `
    -ReleaseDirectory $releaseDirectory -Version $Version
Write-Host "kritzel installer: $installerPath"
Write-Host "kritzel release artifacts: $releaseDirectory"

# Tests kritzel and builds its installer in artifacts\release.
# Everything in that folder belongs to one GitHub release: the installer for new
# people, the rest for the updates of those who have kritzel already.
param([switch] $SkipTests)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$root = Split-Path $PSScriptRoot
$version = (Get-Content "$root\VERSION" -Raw).Trim()
$publish = "$root\artifacts\publish"
$release = "$root\artifacts\release"
$tools = "$root\.tools"

if (-not $SkipTests) { dotnet test "$root\Kritzel.slnx" --configuration Release }

Remove-Item $publish, $release -Recurse -Force -ErrorAction Ignore
dotnet publish "$root\src\Kritzel.App" --configuration Release --runtime win-x64 --self-contained --output $publish

# Intel's OpenVINO runs the speech model on the NPU of newer Intel processors.
# Its Python package is a zip file with the libraries and their licences; only
# those the NPU needs go into the installer.
$openVino = @{
    Url    = 'https://files.pythonhosted.org/packages/e9/40/16fb49e27db79ce58606c896f399fbe180afa477c4ae98b818595a733250/openvino-2026.5.0-23836-cp313-cp313-win_amd64.whl'
    Sha256 = 'c1880df70f8ed3cd03b7daf5f6e5c7c7b4cc88f087fc6c0578111c43d35bdaa1'
    File   = "$tools\openvino-2026.5.0.zip"
}
$libraries = 'openvino', 'openvino_c', 'openvino_ir_frontend', 'openvino_intel_cpu_plugin', 'openvino_intel_npu_plugin',
    'openvino_intel_npu_compiler_loader', 'openvino_intel_npu_vm_runtime', 'tbb12', 'tbbmalloc'
New-Item $tools, "$publish\openvino", "$publish\Licenses\OpenVINO" -ItemType Directory -Force | Out-Null
if (-not (Test-Path $openVino.File)) { Invoke-WebRequest $openVino.Url -OutFile $openVino.File }
if ((Get-FileHash $openVino.File).Hash -ne $openVino.Sha256) { throw "$($openVino.File) is not the expected download." }
$package = [IO.Compression.ZipFile]::OpenRead($openVino.File)
try {
    $wanted = @($libraries | ForEach-Object { "openvino/libs/$_.dll" })
    $found = @($package.Entries | Where-Object FullName -in $wanted)
    if ($found.Count -ne $wanted.Count) { throw 'The OpenVINO package lacks a library.' }
    $found | ForEach-Object { [IO.Compression.ZipFileExtensions]::ExtractToFile($_, "$publish\openvino\$($_.Name)") }
    $package.Entries | Where-Object FullName -like '*.dist-info/licenses/*?' |
        ForEach-Object { [IO.Compression.ZipFileExtensions]::ExtractToFile($_, "$publish\Licenses\OpenVINO\$($_.Name)") }
} finally { $package.Dispose() }

# Compilers write source paths into what they build. An installer for everybody
# must not carry the name of the person who built it.
$named = Get-ChildItem $publish -Recurse -File | Where-Object {
    $bytes = [IO.File]::ReadAllBytes($_.FullName)
    [Text.Encoding]::Latin1.GetString($bytes).Contains($env:USERNAME, 'OrdinalIgnoreCase') -or
    [Text.Encoding]::Unicode.GetString($bytes).Contains($env:USERNAME, 'OrdinalIgnoreCase')
}
if ($named) { throw "These files name the person who built them: $($named.Name -join ', ')" }

if (-not (Test-Path "$tools\vpk.exe")) { dotnet tool install vpk --version 1.2.0 --tool-path $tools }
& "$tools\vpk.exe" pack --packId kritzel --packVersion $version --packDir $publish --mainExe kritzel.exe `
    --packTitle kritzel --packAuthors kritzel --icon "$root\src\Kritzel.App\Assets\kritzel.ico" `
    --runtime win-x64 --outputDir $release

Get-ChildItem $release | Format-Table Name, Length

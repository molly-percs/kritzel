# Tests kritzel and builds its installers in artifacts\release.
# Everything in that folder belongs to one GitHub release: kritzel-Setup.exe for
# new people, the two installers it chooses from, and the rest for the updates of
# those who have kritzel already.
#
# With a code signing certificate, KRITZEL_SIGN holds the command that signs one
# file, with {{file}} in place of its path. Without it nothing is signed, and
# Windows warns whoever runs the installer.
param(
    [switch] $SkipTests,
    # Where kritzel-Setup.exe looks for the other two, when it is not this version's GitHub release.
    [string] $DownloadFrom
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$root = Split-Path $PSScriptRoot
$version = (Get-Content "$root\VERSION" -Raw).Trim()
$release = "$root\artifacts\release"
$tools = "$root\.tools"
$sign = @(if ($env:KRITZEL_SIGN) { '--signTemplate', $env:KRITZEL_SIGN })

# The channel is the name an installed kritzel looks for its updates under. The
# first release had the Intel version alone, under Velopack's own name for it,
# and those who have it would lose their updates under any other.
$kinds = @(
    @{ Runtime = 'win-x64'; Channel = 'win' }
    @{ Runtime = 'win-arm64'; Channel = 'win-arm64' }
)

if (-not $SkipTests) { dotnet test "$root\Kritzel.slnx" --configuration Release }

New-Item $tools -ItemType Directory -Force | Out-Null
if (-not (Test-Path "$tools\vpk.exe")) { dotnet tool install vpk --version 1.2.0 --tool-path $tools }
Remove-Item $release, "$root\artifacts\publish*" -Recurse -Force -ErrorAction Ignore

# Intel's OpenVINO runs the speech model on the NPU of newer Intel processors.
# Its Python package is a zip file with the libraries and their licences; only
# those the NPU needs go into the installer.
function Add-OpenVino([string] $publish) {
    $openVino = @{
        Url    = 'https://files.pythonhosted.org/packages/e9/40/16fb49e27db79ce58606c896f399fbe180afa477c4ae98b818595a733250/openvino-2026.5.0-23836-cp313-cp313-win_amd64.whl'
        Sha256 = 'c1880df70f8ed3cd03b7daf5f6e5c7c7b4cc88f087fc6c0578111c43d35bdaa1'
        File   = "$tools\openvino-2026.5.0.zip"
    }
    $libraries = 'openvino', 'openvino_c', 'openvino_ir_frontend', 'openvino_intel_cpu_plugin', 'openvino_intel_npu_plugin',
        'openvino_intel_npu_compiler_loader', 'openvino_intel_npu_vm_runtime', 'tbb12', 'tbbmalloc'
    New-Item "$publish\openvino", "$publish\Licenses\OpenVINO" -ItemType Directory -Force | Out-Null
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
}

# Compilers write source paths into what they build. An installer for everybody
# must not carry the name of the person who built it.
function Assert-Nameless([string] $folder) {
    $named = Get-ChildItem $folder -Recurse -File | Where-Object {
        $bytes = [IO.File]::ReadAllBytes($_.FullName)
        [Text.Encoding]::Latin1.GetString($bytes).Contains($env:USERNAME, 'OrdinalIgnoreCase') -or
        [Text.Encoding]::Unicode.GetString($bytes).Contains($env:USERNAME, 'OrdinalIgnoreCase')
    }
    if ($named) { throw "These files name the person who built them: $($named.Name -join ', ')" }
}

foreach ($kind in $kinds) {
    $publish = "$root\artifacts\publish-$($kind.Runtime)"
    dotnet publish "$root\src\Kritzel.App" --configuration Release --runtime $kind.Runtime --self-contained --output $publish
    if ($kind.Runtime -eq 'win-x64') { Add-OpenVino $publish }
    Assert-Nameless $publish
    & "$tools\vpk.exe" pack --packId kritzel --packVersion $version --packDir $publish --mainExe kritzel.exe `
        --packTitle kritzel --packAuthors kritzel --icon "$root\src\Kritzel.App\Assets\kritzel.ico" `
        --runtime $kind.Runtime --channel $kind.Channel --outputDir $release @sign
}

# The one download for everybody knows the sums of the two installers and starts nothing else.
$sums = @{}
foreach ($kind in $kinds) { $sums[$kind.Runtime] = (Get-FileHash "$release\kritzel-$($kind.Channel)-Setup.exe").Hash }
$from = @(if ($DownloadFrom) { "-p:DownloadFrom=$DownloadFrom" })
$setup = "$root\artifacts\publish-setup"
dotnet publish "$root\src\Kritzel.Setup" --configuration Release --output $setup "-p:SumOfX64=$($sums['win-x64'])" "-p:SumOfArm64=$($sums['win-arm64'])" @from
Assert-Nameless $setup
Copy-Item "$setup\kritzel-Setup.exe" $release
if ($env:KRITZEL_SIGN) {
    cmd /c $env:KRITZEL_SIGN.Replace('{{file}}', "`"$release\kritzel-Setup.exe`"")
}

Get-ChildItem $release | Format-Table Name, Length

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

# What runs the speech model on the NPU of newer processors. Both packages are zip
# files with the libraries and their licences; only those the NPU needs go into the
# installer.
$accelerators = @{
    'win-x64' = @{
        Url       = 'https://files.pythonhosted.org/packages/e9/40/16fb49e27db79ce58606c896f399fbe180afa477c4ae98b818595a733250/openvino-2026.5.0-23836-cp313-cp313-win_amd64.whl'
        Sha256    = 'c1880df70f8ed3cd03b7daf5f6e5c7c7b4cc88f087fc6c0578111c43d35bdaa1'
        File      = 'openvino-2026.5.0.zip'
        Folder    = 'openvino'
        Libraries = 'openvino', 'openvino_c', 'openvino_ir_frontend', 'openvino_intel_cpu_plugin', 'openvino_intel_npu_plugin',
            'openvino_intel_npu_compiler_loader', 'openvino_intel_npu_vm_runtime', 'tbb12', 'tbbmalloc' | ForEach-Object { "openvino/libs/$_.dll" }
        Licences  = 'OpenVINO'
        Texts     = '*.dist-info/licenses/*?'
    }
    # Qualcomm's addition to the ONNX Runtime that comes with sherpa-onnx, for the Hexagon in every
    # Snapdragon X. Its translator, two hundred megabytes, stays out: the model comes translated.
    'win-arm64' = @{
        Url       = 'https://api.nuget.org/v3-flatcontainer/qualcomm.ml.onnxruntime.qnn/2.9.0/qualcomm.ml.onnxruntime.qnn.2.9.0.nupkg'
        Sha256    = 'bee5ab71abc651fc4f6b2d592801e63f32786f56f8ca027e5a82b0d35bdcfbce'
        File      = 'onnxruntime-qnn-2.9.0.zip'
        Folder    = 'hexagon'
        Libraries = 'onnxruntime_providers_qnn.dll', 'QnnHtp.dll', 'QnnSystem.dll', 'QnnHtpV73Stub.dll', 'libQnnHtpV73Skel.so', 'libqnnhtpv73.cat' |
            ForEach-Object { "runtimes/win-arm64/native/$_" }
        Licences  = 'Qualcomm'
        Texts     = '*LICENSE*', 'ThirdPartyNotices.txt'
    }
}
function Add-Accelerator([string] $publish, [hashtable] $from) {
    $file = "$tools\$($from.File)"
    New-Item "$publish\$($from.Folder)", "$publish\Licenses\$($from.Licences)" -ItemType Directory -Force | Out-Null
    if (-not (Test-Path $file)) { Invoke-WebRequest $from.Url -OutFile $file }
    if ((Get-FileHash $file).Hash -ne $from.Sha256) { throw "$file is not the expected download." }
    $package = [IO.Compression.ZipFile]::OpenRead($file)
    try {
        $found = @($package.Entries | Where-Object FullName -in $from.Libraries)
        if ($found.Count -ne $from.Libraries.Count) { throw "$($from.File) lacks a library." }
        $found | ForEach-Object { [IO.Compression.ZipFileExtensions]::ExtractToFile($_, "$publish\$($from.Folder)\$($_.Name)") }
        foreach ($text in $from.Texts) {
            $package.Entries | Where-Object FullName -like $text |
                ForEach-Object { [IO.Compression.ZipFileExtensions]::ExtractToFile($_, "$publish\Licenses\$($from.Licences)\$($_.Name)") }
        }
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
    # An installer without the libraries that tell voices apart would look fine and be wrong; see Voices.targets.
    dotnet publish "$root\src\Kritzel.App" --configuration Release --runtime $kind.Runtime --self-contained --output $publish -p:VoicesRequired=true
    Add-Accelerator $publish $accelerators[$kind.Runtime]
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

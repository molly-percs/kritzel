# Lets Windows read a text aloud into a file, has kritzel write it down and
# counts the words that came back: the whole way from sound to text on this
# computer. Nothing is played and nothing is recorded.
#
#   ./scripts/Test-Speech.ps1                      this computer's own kind of processor
#   ./scripts/Test-Speech.ps1 -Runtime win-x64     the Intel and AMD version, which Windows on ARM can run too
#   ./scripts/Test-Speech.ps1 -Minutes 4           longer speech, to measure the speed
#   ./scripts/Test-Speech.ps1 -Npu                 on the NPU, with the libraries Build-Release.ps1 left in artifacts
#
# The speech model (671 MB, for an NPU 1.2 GB more) is fetched into -Data the first time.
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string] $Runtime = $(if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'win-arm64' } else { 'win-x64' }),
    [string] $Data = "$(Split-Path $PSScriptRoot)\.tools\speech",
    [double] $Minutes = 0.3,
    [switch] $Npu
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$harness = "$root\artifacts\harness-$Runtime"

$texts = @{
    de = 'Guten Morgen zusammen. Wir sprechen heute über den neuen Webshop. Die Agentur hat gestern den ersten Entwurf geschickt, und die Kollegen aus dem Vertrieb finden ihn gut. Bis Freitag brauchen wir eine Liste mit allen Produkten. Danach entscheiden wir gemeinsam, wann die Seite online geht.'
    en = 'Good morning everybody. Today we are talking about the new website. The agency sent the first draft yesterday, and our colleagues in sales like it. By Friday we need a list of all products. After that we will decide together when the page goes online.'
}

dotnet publish "$root\tests\Kritzel.Live.Harness" --configuration Release --runtime $Runtime --self-contained --output $harness --verbosity quiet
if ($LASTEXITCODE) { throw 'The test program did not build.' }
New-Item $Data -ItemType Directory -Force | Out-Null
if ($Npu) {
    foreach ($folder in 'openvino', 'hexagon') {
        $libraries = "$root\artifacts\publish-$Runtime\$folder"
        if (Test-Path $libraries) { Copy-Item $libraries $harness -Recurse -Force }
    }
}

function Get-Words([string] $text) { , @([regex]::Matches($text.ToLowerInvariant(), '\p{L}+').Value) }

# Reading one text takes about twenty seconds.
$times = [Math]::Max(1, [Math]::Round($Minutes * 3))
$heard = 0
foreach ($language in $texts.Keys | Sort-Object) {
    $sound = "$Data\$language.wav"
    # Windows' voices are reached through Windows PowerShell, which every Windows has.
    $script = @"
`$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.Speech
`$voice = New-Object System.Speech.Synthesis.SpeechSynthesizer
`$name = (`$voice.GetInstalledVoices() | Where-Object { `$_.VoiceInfo.Culture.TwoLetterISOLanguageName -eq '$language' } | Select-Object -First 1).VoiceInfo.Name
if (-not `$name) { exit 3 }
`$voice.SelectVoice(`$name)
`$format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, 'Sixteen', 'Mono')
`$voice.SetOutputToWaveFile('$($sound.Replace("'", "''"))', `$format)
foreach (`$time in 1..$times) { `$voice.Speak('$($texts[$language])') }
`$voice.Dispose()
"@
    powershell.exe -NoProfile -NonInteractive -OutputFormat Text -EncodedCommand ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script)))
    if ($LASTEXITCODE -eq 3) { "$language`: no voice on this computer"; continue }
    if ($LASTEXITCODE) { throw "Windows could not read the $language text aloud." }

    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    $answer = & "$harness\Kritzel.Live.Harness.exe" $(if ($Npu) { 'transcribe-npu' } else { 'transcribe' }) $Data - $sound
    if ($LASTEXITCODE) { throw "The transcript failed: $answer" }
    $found = Get-Words (($answer | Select-String '^\[[\d:]+\] them: (.*)').Matches.ForEach({ $_.Groups[1].Value }) -join ' ')
    $wanted = Get-Words $texts[$language] | Select-Object -Unique
    $share = @($wanted | Where-Object { $_ -in $found }).Count / $wanted.Count
    "{0}: {1:P0} of the words, {2}" -f $language, $share, $answer[-1]
    # The voices are artificial, and a word heard slightly differently is not a fault of the computer's.
    if ($share -lt 0.85) { throw "Too few words came back:`n$($answer -join "`n")" }
    $heard++
}
if (-not $heard) { throw 'No voice on this computer reads any of the texts.' }

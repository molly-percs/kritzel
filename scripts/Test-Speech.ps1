# Lets Windows read a text aloud into a file, has kritzel write it down and
# counts the words that came back: the whole way from sound to text on this
# computer. Nothing is played and nothing is recorded.
#
#   ./scripts/Test-Speech.ps1                      this computer's own kind of processor
#   ./scripts/Test-Speech.ps1 -Runtime win-x64     the Intel and AMD version, which Windows on ARM can run too
#   ./scripts/Test-Speech.ps1 -Minutes 4           longer speech, to measure the speed
#   ./scripts/Test-Speech.ps1 -Voices              two voices in turn, to see whether kritzel tells them apart
#   ./scripts/Test-Speech.ps1 -Npu                 on the NPU, with the libraries Build-Release.ps1 left in artifacts
#
# The speech model (671 MB, for an NPU 1.2 GB more, for the voices 104 MB more) is fetched into -Data the first time.
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string] $Runtime = $(if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'win-arm64' } else { 'win-x64' }),
    [string] $Data = "$(Split-Path $PSScriptRoot)\.tools\speech",
    [double] $Minutes = 0.3,
    [switch] $Npu,
    [switch] $Voices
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

# What somebody else answers to these.
$answers = @{
    de = 'Das klingt vernünftig. Ich rufe nachher im Lager an und frage nach den aktuellen Preisen. Einige haben sich im Oktober geändert, deshalb prüfe ich lieber jede Zeile. Größere Bilder wünsche ich mir übrigens auch.'
    en = 'That sounds reasonable. I can call the warehouse this afternoon and ask for current prices. Some of them changed in October, so I would rather check every line. Larger pictures would be nice as well.'
}

function Get-Words([string] $text) { , @([regex]::Matches($text.ToLowerInvariant(), '\p{L}+').Value) }

if ($Voices) {
    $sound = "$Data\voices.wav"
    # A man and a woman in any of the two languages: these voices are artificial, and two of a kind are too alike.
    $script = @"
`$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.Speech
`$voice = New-Object System.Speech.Synthesis.SpeechSynthesizer
`$all = `$voice.GetInstalledVoices() | ForEach-Object VoiceInfo | Where-Object { `$_.Culture.TwoLetterISOLanguageName -in 'de', 'en' }
`$one = `$all | Where-Object Gender -eq 'Male' | Select-Object -First 1
`$other = `$all | Where-Object Gender -eq 'Female' | Select-Object -First 1
if (-not `$one -or -not `$other) { exit 3 }
`$first = @{ de = '$($texts.de)'; en = '$($texts.en)' }[`$one.Culture.TwoLetterISOLanguageName]
`$second = @{ de = '$($answers.de)'; en = '$($answers.en)' }[`$other.Culture.TwoLetterISOLanguageName]
`$format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, 'Sixteen', 'Mono')
`$voice.SetOutputToWaveFile('$($sound.Replace("'", "''"))', `$format)
foreach (`$time in 1..3) {
    `$voice.SelectVoice(`$one.Name); `$voice.Speak(`$first)
    `$voice.SelectVoice(`$other.Name); `$voice.Speak(`$second)
}
`$voice.Dispose()
[Console]::WriteLine(`$first)
[Console]::WriteLine(`$second)
"@
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    $script = "[Console]::OutputEncoding = [Text.Encoding]::UTF8`n$script"
    $read = powershell.exe -NoProfile -NonInteractive -OutputFormat Text -EncodedCommand ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script)))
    if ($LASTEXITCODE -eq 3) { 'This computer has no two voices to tell apart.'; return }
    if ($LASTEXITCODE) { throw 'Windows could not read the texts aloud.' }

    $answer = & "$harness\Kritzel.Live.Harness.exe" voices $Data - $sound
    if ($LASTEXITCODE) { throw "The transcript failed: $answer" }
    $answer = $answer -notmatch '^turn '
    $lines = ($answer | Select-String '^\[[\d:]+\] (them[^:]*): (.*)').Matches
    $labels = @($lines | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
    if ($labels.Count -ne 2) { throw "Two voices spoke, and kritzel heard $($labels.Count):`n$($answer -join "`n")" }
    # Only words one of them alone says tell whose line it is. The first voice speaks first.
    $first, $second = $read | ForEach-Object { Get-Words $_ }
    $right = $wrong = 0
    foreach ($line in $lines) {
        $own, $foreign = if ($line.Groups[1].Value -eq $labels[0]) { $first, $second } else { $second, $first }
        $words = Get-Words $line.Groups[2].Value
        foreach ($word in $words) {
            if ($word -in $own -and $word -notin $foreign) { $right++ } elseif ($word -in $foreign -and $word -notin $own) { $wrong++ }
        }
    }
    $share = $right / [Math]::Max(1, $right + $wrong)
    "Two voices, {0:P0} of {1} words with the right one, {2}" -f $share, ($right + $wrong), $answer[-1]
    if ($share -lt 0.9 -or $right -lt 60) { throw "Too many words went to the wrong voice:`n$($answer -join "`n")" }
    return
}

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

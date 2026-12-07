# Audio Cleanup tests. Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tests\audiocleanup.ps1 [-speed]
# Needs dist\Konbini.exe built first. Generates its own sounds with ffmpeg and measures each fix.
# -speed also times a 10-minute file with each preset.
param([switch]$speed)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$FF = $asm.GetType('Konbini.Video.Ffmpeg'); $AC = $asm.GetType('Konbini.Video.AudioCleanup'); $OptT = $asm.GetType('Konbini.Video.CleanupOptions')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
function Ff([string[]]$a) { $null = $FF.GetMethod('Run').Invoke($null, @([Collections.Generic.IList[string]]$a, [double]0, $null, $null)) }
function Log([string[]]$a) { $FF.GetMethod('RunCapture').Invoke($null, @([Collections.Generic.IList[string]]$a, [double]0, $null, $null)) }
function Probe($p) { $FF.GetMethod('Probe').Invoke($null, @([string]$p)) }
function Preset($i) { $OptT.GetMethod('Preset').Invoke($null, @([int]$i)) }
function Opt([hashtable]$h) { $o = [Activator]::CreateInstance($OptT); $o.Rumble = $false; $o.Noise = 0; $o.Loudness = 0; foreach ($k in $h.Keys) { $o.$k = $h[$k] }; $o }
function Clean($src, $dst, $o, $cancel = $false) {
    $c = if ($cancel) { [Func[bool]]{ $true } } else { [Func[bool]]{ $false } }
    $AC.GetMethod('Run').Invoke($null, [object[]]@([string]$src, [string]$dst, $o, (Probe $src), $null, $c))
}
function Lufs($p) {
    $m = $AC.GetMethod('Measured', [Reflection.BindingFlags]'NonPublic,Static').Invoke($null, @([string](Log @('-i', $p, '-map', '0:a:0', '-af', 'loudnorm=print_format=json', '-f', 'null', '-'))))
    @{ I = $m['input_i']; TP = $m['input_tp'] }
}
# RMS (dB) of a band and time range: e.g. Band $p 'bandpass=f=50:width_type=q:w=5' 0 10
function Rms($p, $filter, $from, $to) {
    $f = "atrim=$($from):$($to)" + $(if ($filter) { ",$filter" } else { '' }) + ',astats=measure_overall=RMS_level:measure_perchannel=none'
    $l = Log @('-i', $p, '-map', '0:a:0', '-af', $f, '-f', 'null', '-')
    $m = [regex]::Matches($l, 'RMS level dB:\s*(-?[\d.]+|-inf)'); $v = $m[$m.Count - 1].Groups[1].Value
    if ($v -eq '-inf') { -150 } else { [double]::Parse($v, [Globalization.CultureInfo]::InvariantCulture) }
}
function Hash($p) { $f = Join-Path $T ('h' + [guid]::NewGuid().ToString('N').Substring(0, 6) + '.md5'); Ff @('-i', $p, '-map', '0:v:0', '-c', 'copy', '-f', 'md5', '-y', $f); [IO.File]::ReadAllText($f) }

$T = Join-Path $env:TEMP ("konbini-ac-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $T | Out-Null
try {
    $DM = $asm.GetType('Konbini.Deps.DepManager'); $dep = $FF.GetProperty('Dep').GetValue($null)
    if (Test-Path "$PSScriptRoot\..\models\ffmpeg.exe") { $DM.GetMethod('InstallFromFile').Invoke($null, @($dep, [string](Resolve-Path "$PSScriptRoot\..\models\ffmpeg.exe"))) }
    else { $DM.GetMethod('EnsureInstalled').Invoke($null, [object[]]@($dep, $null, $null)) }

    # 20 s: a quiet "voice" tone (400 Hz, on for 5 s, off for 5 s, twice) over steady hiss, 50 Hz hum and 25 Hz rumble.
    $dirty = Join-Path $T 'dirty recording ü.wav'
    Ff @('-f','lavfi','-i','sine=f=400:d=20,volume=0.08,volume=enable=''between(mod(t,10),5,10)'':volume=0',
         '-f','lavfi','-i','anoisesrc=d=20:c=pink:a=0.01', '-f','lavfi','-i','sine=f=50:d=20,volume=0.05', '-f','lavfi','-i','sine=f=25:d=20,volume=0.08',
         '-filter_complex','[0][1][2][3]amix=inputs=4:normalize=0', '-ar','48000','-y',$dirty)

    # ---- filter chains ----
    $chain = $AC.GetMethod('Chain').Invoke($null, @((Preset 0)))
    Check 'voice preset chain' ($chain -match '^highpass=f=80' -and $chain -match 'adeclick' -and $chain -match 'afftdn=nr=14' -and $chain -match 'deesser') $chain
    Check 'music preset has no filters' ($AC.GetMethod('Chain').Invoke($null, @((Preset 2))) -eq '')
    Check 'hum notches 50 Hz and harmonics' (($AC.GetMethod('Chain').Invoke($null, @((Opt @{ Hum = 50 })))) -match 'bandreject=f=50:.*f=100:.*f=150:.*f=200:')

    # ---- loudness: two-pass to −14 LUFS, peaks capped ----
    $before = Lufs $dirty
    $o = Join-Path $T 'video.wav'; $r = Clean $dirty $o (Preset 1); $after = Lufs $o
    Check 'loudness reaches −14 LUFS' ([math]::Abs($after.I + 14) -lt 1 -and $after.TP -le -1.0) "before $($before.I), after $($after.I) LUFS, peak $($after.TP)"
    Check 'result reports before and after' ([math]::Abs($r.Before - $before.I) -lt 1.5 -and [math]::Abs($r.After + 14) -lt 1) "$($r.Before) -> $($r.After)"
    $o16 = Join-Path $T 'pod.wav'; $null = Clean $dirty $o16 (Opt @{ Loudness = -16 }); $l16 = Lufs $o16
    Check 'podcast target −16' ([math]::Abs($l16.I + 16) -lt 1) "$($l16.I)"

    # ---- individual fixes, level unchanged so dB compare directly ----
    $n = Join-Path $T 'noise.wav'; $null = Clean $dirty $n (Opt @{ Noise = 3 })
    $hissA = Rms $dirty 'highpass=f=1000' 6 9; $hissB = Rms $n 'highpass=f=1000' 6 9
    Check 'noise reduction lowers the hiss' (($hissA - $hissB) -ge 6) ("{0:0.0} -> {1:0.0} dB" -f $hissA, $hissB)
    $toneA = Rms $dirty 'bandpass=f=400:width_type=q:w=8' 1 4; $toneB = Rms $n 'bandpass=f=400:width_type=q:w=8' 1 4
    Check 'noise reduction keeps the voice' ([math]::Abs($toneA - $toneB) -lt 3) ("{0:0.0} -> {1:0.0} dB" -f $toneA, $toneB)
    $h = Join-Path $T 'hum.wav'; $null = Clean $dirty $h (Opt @{ Hum = 50 })
    $humA = Rms $dirty 'bandpass=f=50:width_type=q:w=10' 6 9; $humB = Rms $h 'bandpass=f=50:width_type=q:w=10' 6 9
    Check 'hum removed' (($humA - $humB) -ge 15) ("{0:0.0} -> {1:0.0} dB" -f $humA, $humB)
    $rb = Join-Path $T 'rumble.wav'; $null = Clean $dirty $rb (Opt @{ Rumble = $true })
    $rA = Rms $dirty 'lowpass=f=30,lowpass=f=30' 6 9; $rB = Rms $rb 'lowpass=f=30,lowpass=f=30' 6 9
    Check 'rumble removed' (($rA - $rB) -ge 10) ("{0:0.0} -> {1:0.0} dB" -f $rA, $rB)

    # ---- formats ----
    $mp3 = Join-Path $T 'song.mp3'; Ff @('-i', $dirty, '-c:a', 'libmp3lame', '-b:a', '128k', '-y', $mp3)
    $ogg = Join-Path $T 'memo.ogg'; Ff @('-i', $dirty, '-c:a', 'libvorbis', '-y', $ogg)
    $ext = { param($p) $AC.GetMethod('ExtensionFor').Invoke($null, @([string]$p, (Probe $p))) }
    Check 'formats: wav/mp3 kept, ogg becomes m4a' ((& $ext $dirty) -eq '.wav' -and (& $ext $mp3) -eq '.mp3' -and (& $ext $ogg) -eq '.m4a')
    $o = Join-Path $T 'song_clean.mp3'; $null = Clean $mp3 $o (Preset 2); $p = Probe $o
    Check 'mp3 in, mp3 out' ($p.AudioCodec -eq 'mp3' -and [math]::Abs($p.Duration - 20) -lt 0.2) "$($p.AudioCodec) $($p.Duration)s"

    # ---- video: picture copied bit for bit, sound replaced ----
    $vid = Join-Path $T 'talk.mp4'
    Ff @('-f','lavfi','-i','testsrc2=size=640x360:rate=30:duration=20','-i',$dirty,'-map','0:v','-map','1:a','-c:v','libx264','-preset','ultrafast','-c:a','aac','-shortest','-y',$vid)
    Check 'video keeps .mp4' ((& $ext $vid) -eq '.mp4')
    $o = Join-Path $T 'talk_clean.mp4'; $null = Clean $vid $o (Preset 1); $p = Probe $o
    $hv = [regex]::Match((Hash $vid), 'MD5=\w+').Value; $ho = [regex]::Match((Hash $o), 'MD5=\w+').Value
    Check 'video stream copied unchanged' ($hv -and $hv -eq $ho -and $p.HasVideo -and $p.HasAudio -and $p.AudioCodec -eq 'aac') "$hv"
    Check 'video sound normalised' ([math]::Abs((Lufs $o).I + 14) -lt 1)
    $avi = Join-Path $T 'old.avi'; Ff @('-f','lavfi','-i','testsrc2=size=320x240:rate=25:duration=3','-f','lavfi','-i','sine=d=3','-c:v','mpeg4','-c:a','pcm_s16le','-y',$avi)
    Check 'other video containers become mkv' ((& $ext $avi) -eq '.mkv')
    $o = Join-Path $T 'old_clean.mkv'; $null = Clean $avi $o (Preset 1)
    Check 'avi cleaned into mkv' ((Probe $o).HasVideo)

    # ---- edge cases ----
    $mute = Join-Path $T 'mute.mp4'; Ff @('-f','lavfi','-i','testsrc2=size=320x240:rate=25:duration=2','-c:v','libx264','-preset','ultrafast','-y',$mute)
    try { Clean $mute (Join-Path $T 'mute_c.mp4') (Preset 1) | Out-Null; Check 'video without sound refused' $false } catch { $m = (Inner $_.Exception).Message; Check 'video without sound refused' ($m -like '*no sound*') $m }
    $sil = Join-Path $T 'silence.wav'; Ff @('-f','lavfi','-i','anullsrc=r=48000:cl=stereo','-t','3','-y',$sil)
    $o = Join-Path $T 'silence_c.wav'; $r = Clean $sil $o (Preset 1)
    Check 'silence: level left alone, still written' ((Test-Path $o) -and $r.Before -le -70) "$($r.Before)"
    try { Clean $dirty (Join-Path $T 'cancel.wav') (Preset 0) $true | Out-Null; Check 'cancel' $false } catch { Check 'cancel' ((Inner $_.Exception) -is [OperationCanceledException]) }
    Start-Sleep -m 300
    Check 'no ffmpeg left running' ($FF.GetProperty('RunningCount').GetValue($null) -eq 0)

    # ---- preview audio ----
    $pcm = $AC.GetMethod('PreviewPcm').Invoke($null, [object[]]@([string]$dirty, [double]6, [double]10, (Preset 0), $true))
    Check 'preview: 10 s of 48 kHz stereo' ([math]::Abs($pcm.Length - 10 * 48000 * 4) -lt 48000 * 4 * 0.1) "$($pcm.Length) bytes"

    # ---- the tool ----
    $tool = [Activator]::CreateInstance($asm.GetType('Konbini.AudioCleanupTool'))
    $form = New-Object Windows.Forms.Form; $form.Width = 1150; $form.Height = 780
    $panel = $tool.CreateView(); $form.Controls.Add($panel); $form.Show()
    Check 'tool: default suffix' ($panel.Suffix -eq '_clean-video') $panel.Suffix
    $combos = @(); function FindC($c) { foreach ($x in $c.Controls) { if ($x -is [Windows.Forms.ComboBox]) { $script:combos += $x }; FindC $x } }; FindC $panel
    $presetBox = $combos | Where-Object { $_.Items.Contains('Custom') }; $noiseBox = $combos | Where-Object { $_.Items.Contains('Strong') }
    $presetBox.SelectedIndex = 0; [Windows.Forms.Application]::DoEvents()
    Check 'tool: voice preset suffix' ($panel.Suffix -eq '_clean-voice') $panel.Suffix
    $noiseBox.SelectedIndex = 3; [Windows.Forms.Application]::DoEvents()
    Check 'tool: changing a setting switches to Custom' ($presetBox.SelectedIndex -eq 3 -and $panel.Suffix -eq '_clean') $panel.Suffix
    $presetBox.SelectedIndex = 1
    $panel.AddFiles([string[]]@($dirty, $vid))
    $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt 15000 -and @($panel.List.Items | Where-Object { $_.SubItems[1].Text -eq '…' }).Count -gt 0) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }
    $descs = $panel.List.Items | ForEach-Object { $_.SubItems[1].Text }
    Check 'tool: files described' ($descs[0] -like 'Audio*' -and $descs[1] -like 'Video*') ($descs -join ' | ')
    $panel.StartRun() | Out-Null
    $sw = [Diagnostics.Stopwatch]::StartNew(); while ($panel.Busy -and $sw.ElapsedMilliseconds -lt 60000) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }
    $res = $panel.List.Items | ForEach-Object { $_.SubItems[3].Text }
    Check 'tool: outputs written with loudness shown' ((Test-Path (Join-Path $T 'dirty recording ü_clean-video.wav')) -and (Test-Path (Join-Path $T 'talk_clean-video.mp4')) -and $res[0] -match 'LUFS') ($res -join ' | ')
    Check 'tool: no temp files left' (@(Get-ChildItem $T -Force -Filter '*.konbini-*').Count -eq 0)
    $form.Close()

    # ---- Home ----
    $HS = $asm.GetType('Konbini.HomeSuggest'); $tools = $asm.GetType('Konbini.ToolRegistry').GetMethod('All').Invoke($null, @())
    $an = $HS.GetMethod('Analyse').Invoke($null, [object[]]@([string[]]@($mp3), $tools, [Func[bool]]{ $false }))
    $s = $an.Suggestions | Where-Object { $_.Tool.Name -eq 'Audio Cleanup' }
    Check 'home: audio offers one-click Clean up' ($s -and $s.Quick -eq 'Clean up') (($an.Suggestions | ForEach-Object { $_.Tool.Name }) -join ', ')
    $an = $HS.GetMethod('Analyse').Invoke($null, [object[]]@([string[]]@($vid), $tools, [Func[bool]]{ $false }))
    Check 'home: video includes Audio Cleanup' (@($an.Suggestions | Where-Object { $_.Tool.Name -eq 'Audio Cleanup' }).Count -eq 1)

    if ($speed) {
        $long = Join-Path $T 'ten minutes.wav'
        Ff @('-f','lavfi','-i','sine=f=300:d=600,volume=0.1','-f','lavfi','-i','anoisesrc=d=600:c=pink:a=0.02','-filter_complex','[0][1]amix=inputs=2:normalize=0','-ar','48000','-y',$long)
        foreach ($i in 2, 1, 0) {
            $sw = [Diagnostics.Stopwatch]::StartNew(); $null = Clean $long (Join-Path $T "speed$i.wav") (Preset $i)
            Write-Host ("SPEED 10-minute file, {0}: {1:0.0} s ({2:0}x real time)" -f @('voice','video','music')[$i], $sw.Elapsed.TotalSeconds, (600 / $sw.Elapsed.TotalSeconds))
        }
    }
}
finally { Remove-Item $T -Recurse -Force -ErrorAction SilentlyContinue }
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'ALL PASS' }

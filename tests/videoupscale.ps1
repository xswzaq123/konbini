# Video Upscaler tests. Usage: powershell -MTA -NoProfile -ExecutionPolicy Bypass -File tests\videoupscale.ps1 [-cpu]
# Needs dist\Konbini.exe built first. -MTA is required (Windows ML). Generates its own small test clips with ffmpeg.
param([switch]$cpu)
$ErrorActionPreference = 'Stop'
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe"))
$FF = $asm.GetType('Konbini.Video.Ffmpeg'); $VU = $asm.GetType('Konbini.Video.VideoUpscale')
$OptT = $asm.GetType('Konbini.Video.UpscaleOptions'); $AI = $asm.GetType('Konbini.Upscale.AiUpscaler')
if ($cpu) { $AI.GetField('ForceCpu').SetValue($null, $true) }
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Probe($p) { $FF.GetMethod('Probe').Invoke($null, @([string]$p)) }
function Ff([string[]]$a, [double]$dur) { $FF.GetMethod('Run').Invoke($null, @([Collections.Generic.IList[string]]$a, $dur, $null, $null)) }
function Opt($ai, $scale) { $o = [Activator]::CreateInstance($OptT); $o.Ai = $ai; $o.Scale = $scale; $o }
# progress is called on this thread only in AI mode; Fast mode reports from ffmpeg's output thread, so pass none there.
function Up($src, $dst, $o, $cancel, $prog) {
    $cb = if ($cancel) { [Func[bool]]$cancel } else { [Func[bool]]{ $false } }
    $VU.GetMethod('Run').Invoke($null, [object[]]@([string]$src, [string]$dst, $o, (Probe $src), $prog, $cb))
}
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
# Counts decoded frames by rendering each to one 16x16 gray frame (256 bytes).
function Frames($p) { $raw = Join-Path $T 'count.raw'; Ff @('-i', $p, '-map', '0:v:0', '-vf', 'scale=16:16', '-f', 'rawvideo', '-pix_fmt', 'gray', '-y', $raw) 0 | Out-Null; [int]((Get-Item $raw).Length / 256) }

$T = Join-Path $env:TEMP ("konbini-vu-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $T | Out-Null
try {
    $DM = $asm.GetType('Konbini.Deps.DepManager'); $dep = $FF.GetProperty('Dep').GetValue($null)
    if (Test-Path "$PSScriptRoot\..\models\ffmpeg.exe") { $DM.GetMethod('InstallFromFile').Invoke($null, @($dep, [string](Resolve-Path "$PSScriptRoot\..\models\ffmpeg.exe"))) }
    else { $DM.GetMethod('EnsureInstalled').Invoke($null, [object[]]@($dep, $null, $null)) }
    Check 'engine installed' ($FF.GetProperty('Available').GetValue($null))
    Check 'AI model loads' ($AI.GetProperty('Available').GetValue($null)) $AI.GetProperty('DeviceName').GetValue($null)

    # ---- clips: small with PCM audio (must be re-encoded to AAC), odd-sized, too big for 2x, and 720p ----
    $small = Join-Path $T 'small clip ünï.mov'
    Ff @('-f','lavfi','-i','testsrc2=size=320x240:rate=25:duration=2','-f','lavfi','-i','sine=frequency=440:duration=2',
         '-c:v','libx264','-preset','ultrafast','-crf','16','-c:a','pcm_s16le','-shortest','-y',$small) 2
    $odd = Join-Path $T 'odd.mp4'
    Ff @('-f','lavfi','-i','testsrc2=size=320x180:rate=24:duration=1','-vf','scale=321:181','-c:v','libx264','-preset','ultrafast','-pix_fmt','yuv444p','-an','-y',$odd) 1
    $huge = Join-Path $T 'huge.mp4'
    Ff @('-f','lavfi','-i','color=c=gray:size=2000x1200:rate=10:duration=1','-c:v','libx264','-preset','ultrafast','-an','-y',$huge) 1
    $hd = Join-Path $T 'hd.mp4'
    Ff @('-f','lavfi','-i','testsrc2=size=1280x720:rate=10:duration=1','-c:v','libx264','-preset','ultrafast','-an','-y',$hd) 1
    $srcFrames = Frames $small

    # ---- scale limits ----
    Check 'fit 2x for 320x240' ($VU.GetMethod('FitScale').Invoke($null, @(320, 240, 2)) -eq 2)
    Check 'fit 4x->3x for 720p (4K cap)' ($VU.GetMethod('FitScale').Invoke($null, @(1280, 720, 4)) -eq 3)
    Check 'fit portrait 1080x1920 2x (4K portrait)' ($VU.GetMethod('FitScale').Invoke($null, @(1080, 1920, 2)) -eq 2)
    Check 'fit 1200x2000 -> 0' ($VU.GetMethod('FitScale').Invoke($null, @(1200, 2000, 2)) -eq 0)

    # ---- AI 2x: size, frames, duration, audio ----
    $out = Join-Path $T 'ai2.mp4'; $reports = New-Object Collections.ArrayList
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $actT = [Action``1].MakeGenericType($asm.GetType('Konbini.Video.UpscaleProgress'))
    $prog = [Management.Automation.LanguagePrimitives]::ConvertTo({ param($p) [void]$reports.Add($p.Done) }, $actT)
    $used = Up $small $out (Opt $true 2) $null $prog
    $sw.Stop(); $p = Probe $out; $n = Frames $out
    Check 'AI 2x size' ($used -eq 2 -and $p.Width -eq 640 -and $p.Height -eq 480) "$($p.Width)x$($p.Height)"
    Check 'AI 2x frame count' ($n -eq $srcFrames) "$n of $srcFrames"
    Check 'AI 2x duration' ([math]::Abs($p.Duration - 2) -lt 0.15) "$($p.Duration)s"
    Check 'AI 2x audio kept as AAC' ($p.HasAudio -and $p.AudioCodec -eq 'aac') "$($p.AudioCodec)"
    Check 'AI 2x H.264' ($p.VideoCodec -eq 'h264')
    $fps = $srcFrames / $sw.Elapsed.TotalSeconds
    Write-Host ("     320x240 -> 640x480: {0:N1} frames/s ({1:N1} s for {2} frames)" -f $fps, $sw.Elapsed.TotalSeconds, $srcFrames)

    # ---- AI 3x on odd size with H.265: even output, hvc1 ----
    $o = Opt $true 3; $o.Codec = $o.Codec.GetType()::H265
    $out = Join-Path $T 'odd3.mp4'; $null = Up $odd $out $o $null $null; $p = Probe $out
    Check 'AI 3x odd size trimmed to even' ($p.Width -eq 962 -and $p.Height -eq 542 -and $p.VideoCodec -eq 'hevc') "$($p.Width)x$($p.Height) $($p.VideoCodec)"

    # ---- Fast 4x on 720p is capped at 3x (4K) ----
    $out = Join-Path $T 'fast.mp4'; $used = Up $hd $out (Opt $false 4) $null $null; $p = Probe $out
    Check 'Fast 720p 4x -> 4K' ($used -eq 3 -and $p.Width -eq 3840 -and $p.Height -eq 2160) "$($p.Width)x$($p.Height) used ${used}x"
    $out = Join-Path $T 'fast2.mp4'; $null = Up $small $out (Opt $false 2) $null $null; $p = Probe $out
    Check 'Fast 2x with audio' ($p.Width -eq 640 -and $p.HasAudio -and (Frames $out) -eq $srcFrames)

    # ---- too big: friendly error, nothing written ----
    $out = Join-Path $T 'huge-out.mp4'
    try { $null = Up $huge $out (Opt $true 2) $null $null; Check 'past 4K rejected' $false } catch { $e = Inner $_.Exception; Check 'past 4K rejected' ($e.Message -like '*4K*' -and -not (Test-Path $out)) $e.Message }

    # ---- cancel mid-run: no ffmpeg left running ----
    $out = Join-Path $T 'cancel.mp4'; $script:seen = 0
    try { $null = Up $small $out (Opt $true 2) { $script:seen++; $script:seen -gt 3 } $null; Check 'cancel' $false 'finished' }
    catch { $e = Inner $_.Exception; Check 'cancel throws OperationCanceled' ($e -is [OperationCanceledException]) $e.GetType().Name }
    Check 'cancel leaves no ffmpeg running' ($FF.GetProperty('RunningCount').GetValue($null) -eq 0)

    # ---- preview ----
    $ms = 0.0; $sc = 0; $args2 = [object[]]@([string]$small, (Probe $small), (Opt $true 2), $ms, $sc)
    $pics = $VU.GetMethod('Preview').Invoke($null, $args2)
    Check 'preview before/after' ($pics[0].Width -eq 320 -and $pics[1].Width -eq 640 -and $args2[3] -gt 0 -and $args2[4] -eq 2) ("{0:N0} ms per tile" -f $args2[3])
    $pics | ForEach-Object { $_.Dispose() }

    # ---- tool is registered and Home suggests it for videos ----
    $tools = $asm.GetType('Konbini.ToolRegistry').GetMethod('All').Invoke($null, $null)
    Check 'tool registered' (@($tools | Where-Object { $_.Name -eq 'Video Upscaler' }).Count -eq 1)
    $list = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($asm.GetType('Konbini.ITool')))
    foreach ($t in $tools) { $list.Add($t) }
    $a = $asm.GetType('Konbini.HomeSuggest').GetMethod('Analyse').Invoke($null, @([string[]]@($small), $list, [Func[bool]]{ $false }))
    Check 'Home suggests it for videos' (@($a.Suggestions | Where-Object { $_.Tool.Name -eq 'Video Upscaler' -and $_.Files.Count -eq 1 }).Count -eq 1)
} finally {
    Remove-Item -Recurse -Force $T -ErrorAction SilentlyContinue
}
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host "ALL PASS" }

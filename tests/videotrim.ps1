# Video Trimmer tests. Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tests\videotrim.ps1
# Needs dist\Konbini.exe built first. Generates its own clips with ffmpeg.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$exe = (Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path
$asm = [Reflection.Assembly]::LoadFile($exe)
$FF = $asm.GetType('Konbini.Video.Ffmpeg'); $TR = $asm.GetType('Konbini.Video.Trim')
# Player events fire on worker threads; Register-ObjectEvent queues them safely for this thread.
function FrameEvents { @(Get-Event -SourceIdentifier vtFrame -ErrorAction SilentlyContinue) }
function ClearFrames { Get-Event -SourceIdentifier vtFrame -ErrorAction SilentlyContinue | Remove-Event }
function LastFrameT { $e = FrameEvents; if ($e.Count) { $e[$e.Count - 1].SourceArgs[1] } else { -1 } }
function HasEnded { @(Get-Event -SourceIdentifier vtEnded -ErrorAction SilentlyContinue).Count -gt 0 }
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Probe($p) { $FF.GetMethod('Probe').Invoke($null, @([string]$p)) }
function Ff([string[]]$a, [double]$dur) { $null = $FF.GetMethod('Run').Invoke($null, @([Collections.Generic.IList[string]]$a, $dur, $null, $null)) }
function Frames($p) { $raw = Join-Path $T 'count.raw'; Ff @('-i', $p, '-map', '0:v:0', '-vf', 'scale=16:16', '-f', 'rawvideo', '-pix_fmt', 'gray', '-y', $raw) 0; [int]((Get-Item $raw).Length / 256) }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
function Cut($src, $dst, $a, $b, $precise) { $TR.GetMethod('Run').Invoke($null, [object[]]@([string]$src, [string]$dst, [double]$a, [double]$b, [bool]$precise, (Probe $src), $null, [Func[bool]]{ $false })) }
function WaitFor($cond, $ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { if (& $cond) { return $true }; [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }; $false }

$T = Join-Path $env:TEMP ("konbini-vt-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $T | Out-Null
try {
    $DM = $asm.GetType('Konbini.Deps.DepManager'); $dep = $FF.GetProperty('Dep').GetValue($null)
    if (Test-Path "$PSScriptRoot\..\models\ffmpeg.exe") { $DM.GetMethod('InstallFromFile').Invoke($null, @($dep, [string](Resolve-Path "$PSScriptRoot\..\models\ffmpeg.exe"))) }
    else { $DM.GetMethod('EnsureInstalled').Invoke($null, [object[]]@($dep, $null, $null)) }

    # 10 s, 25 fps, keyframe every 2 s (so lossless snapping is visible), with sound. And an MKV.
    $mp4 = Join-Path $T 'clip ünï.mp4'
    Ff @('-f','lavfi','-i','testsrc2=size=640x360:rate=25:duration=10','-f','lavfi','-i','sine=frequency=440:duration=10',
         '-c:v','libx264','-preset','ultrafast','-g','50','-c:a','aac','-shortest','-y',$mp4) 10
    $mkv = Join-Path $T 'clip.mkv'
    Ff @('-f','lavfi','-i','testsrc2=size=320x240:rate=25:duration=6','-f','lavfi','-i','sine=duration=6','-c:v','libx264','-preset','ultrafast','-g','25','-c:a','libopus','-shortest','-y',$mkv) 6

    # ---- engine ----
    $out = Join-Path $T 'precise.mp4'; Cut $mp4 $out 3.0 7.0 $true; $p = Probe $out; $n = Frames $out
    Check 'precise: exact length' ([math]::Abs($p.Duration - 4.0) -lt 0.1 -and $n -eq 100) "$($p.Duration)s, $n frames"
    Check 'precise: has sound' ($p.HasAudio -and $p.VideoCodec -eq 'h264')

    $out = Join-Path $T 'lossless.mp4'; $sw = [Diagnostics.Stopwatch]::StartNew(); Cut $mp4 $out 4.0 8.0 $false; $sw.Stop(); $p = Probe $out
    Check 'lossless: on keyframe, exact' ([math]::Abs($p.Duration - 4.0) -lt 0.15 -and $p.HasAudio) ("{0}s in {1} ms" -f $p.Duration, $sw.ElapsedMilliseconds)
    $out = Join-Path $T 'lossless2.mp4'; Cut $mp4 $out 3.0 7.0 $false; $p = Probe $out
    Check 'lossless: between keyframes keeps at least the range' ($p.Duration -ge 3.9 -and $p.Duration -le 5.2) "$($p.Duration)s"

    $ext = $TR.GetMethod('ExtensionFor').Invoke($null, @([string]$mkv, $false))
    $out = Join-Path $T ("mkv-out" + $ext); Cut $mkv $out 1.0 4.0 $false; $p = Probe $out
    Check 'lossless MKV stays MKV with its sound' ($ext -eq '.mkv' -and $p.AudioCodec -eq 'opus' -and [math]::Abs($p.Duration - 3) -lt 0.2) "$ext $($p.AudioCodec) $($p.Duration)s"
    Check 'precise always MP4' ($TR.GetMethod('ExtensionFor').Invoke($null, @([string]$mkv, $true)) -eq '.mp4')

    try { Cut $mp4 (Join-Path $T 'short.mp4') 5.0 5.05 $true; Check 'too short rejected' $false } catch { Check 'too short rejected' ((Inner $_.Exception).Message -like '*too short*') }
    Check 'time format' ($TR.GetMethod('Format').Invoke($null, @([double]83.25, $true)) -eq '1:23.25' -and $TR.GetMethod('Format').Invoke($null, @([double]3725.0, $false)) -eq '1:02:05.0')

    # ---- preview player ----
    $info = Probe $mp4
    $player = [Activator]::CreateInstance($asm.GetType('Konbini.Video.PreviewPlayer'), @([string]$mp4, $info))
    $null = Register-ObjectEvent -InputObject $player -EventName Frame -SourceIdentifier vtFrame
    $null = Register-ObjectEvent -InputObject $player -EventName Ended -SourceIdentifier vtEnded
    $player.ShowFrameAt(5.0)
    $null = WaitFor { (FrameEvents).Count -gt 0 } 10000
    Check 'player: scrub frame' ((FrameEvents).Count -eq 1 -and $player.FrameWidth -eq 640 -and $player.FrameHeight -eq 360 -and (LastFrameT) -eq 5.0) "$($player.FrameWidth)x$($player.FrameHeight) at $(LastFrameT)"
    ClearFrames
    $player.Play(2.0, 10.0); Start-Sleep -m 1500
    $f = (FrameEvents).Count; $pos = $player.Position
    Check 'player: plays in real time' ($f -ge 20 -and $f -le 45 -and $pos -gt 2.8 -and $pos -lt 4.0) "frames in 1.5 s = $f, position $pos"
    $player.Stop(); Start-Sleep -m 100; $f = (FrameEvents).Count; Start-Sleep -m 400
    Check 'player: stop halts frames' ((FrameEvents).Count -eq $f -and -not $player.Playing)
    $player.Play(8.0, 9.0)
    $ended = WaitFor { HasEnded } 5000
    Check 'player: stops at the Out point' ($ended -and $player.Position -lt 9.0 -and $player.Position -gt 8.8) "position $($player.Position)"
    $player.Dispose()
    Unregister-Event vtFrame; Unregister-Event vtEnded; Get-Event | Remove-Event
    Check 'player: no ffmpeg left' ($FF.GetProperty('RunningCount').GetValue($null) -eq 0)

    # ---- the tool: load, set In/Out in the editor, trim ----
    $asm.GetType('Konbini.Settings').GetMethod('Load').Invoke($null, $null)
    $tool = [Activator]::CreateInstance($asm.GetType('Konbini.VideoTrimmerTool'))
    $form = New-Object Windows.Forms.Form; $form.Size = New-Object Drawing.Size(1200, 800)
    $panel = $tool.CreateView(); $form.Controls.Add($panel); $form.Show()
    $panel.AddFiles([string[]]@($mp4))
    $edT = $asm.GetType('Konbini.TrimEditor')
    function All($c) { $c; foreach ($x in $c.Controls) { All $x } }
    $ed = All $panel | Where-Object { $_.GetType() -eq $edT } | Select-Object -First 1
    $loaded = WaitFor { $ed.CurrentPath -ne $null } 15000
    Check 'tool: editor opens the first video' $loaded
    $bf = [Reflection.BindingFlags]'NonPublic,Instance'
    $tl = $edT.GetField('timeline', $bf).GetValue($ed)
    $tl.Position = 2.0; $edT.GetMethod('SetIn', $bf).Invoke($ed, @([double]2.0))
    $tl.Position = 6.5; $edT.GetMethod('SetOut', $bf).Invoke($ed, @([double]6.5))
    $null = WaitFor { $false } 300
    Check 'tool: list shows the range' ($panel.List.Items[0].SubItems[3].Text -like 'Keep 0:02.0*0:06.5*') $panel.List.Items[0].SubItems[3].Text
    $mode = All $panel | Where-Object { $_ -is [Windows.Forms.ComboBox] } | Select-Object -First 1; $mode.SelectedIndex = 1
    $null = $panel.StartRun()
    $null = WaitFor { -not $panel.Busy } 60000
    $outs = @($panel.LastOutputs)
    $p = if ($outs.Count) { Probe $outs[0] } else { $null }
    Check 'tool: trimmed file written' ($outs.Count -eq 1 -and [math]::Abs($p.Duration - 4.5) -lt 0.1 -and $outs[0] -like '*_trimmed.mp4') "$($outs[0]) $($p.Duration)s"
    $form.Close()
    $null = WaitFor { $false } 300
    Check 'tool: closing leaves no ffmpeg' ($FF.GetProperty('RunningCount').GetValue($null) -eq 0)

    # ---- Home suggests it ----
    $tools = $asm.GetType('Konbini.ToolRegistry').GetMethod('All').Invoke($null, $null)
    $list = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($asm.GetType('Konbini.ITool'))); foreach ($t in $tools) { $list.Add($t) }
    $a = $asm.GetType('Konbini.HomeSuggest').GetMethod('Analyse').Invoke($null, @([string[]]@($mp4), $list, [Func[bool]]{ $false }))
    Check 'Home suggests the trimmer' (@($a.Suggestions | Where-Object { $_.Tool.Name -eq 'Video Trimmer' }).Count -eq 1)
} finally {
    Remove-Item -Recurse -Force $T -ErrorAction SilentlyContinue
}
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host "ALL PASS" }

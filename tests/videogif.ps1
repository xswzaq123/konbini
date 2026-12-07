# Video to GIF tests. Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tests\videogif.ps1
# Needs dist\Konbini.exe built first. Generates its own clips with ffmpeg.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$FF = $asm.GetType('Konbini.Video.Ffmpeg'); $G = $asm.GetType('Konbini.Video.Gif'); $OptT = $asm.GetType('Konbini.Video.GifOptions')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Probe($p) { $FF.GetMethod('Probe').Invoke($null, @([string]$p)) }
function Ff([string[]]$a, [double]$dur) { $null = $FF.GetMethod('Run').Invoke($null, @([Collections.Generic.IList[string]]$a, $dur, $null, $null)) }
function Frames($p) { $raw = Join-Path $T 'count.raw'; Ff @('-i', $p, '-vf', 'scale=16:16', '-f', 'rawvideo', '-pix_fmt', 'gray', '-y', $raw) 0; [int]((Get-Item $raw).Length / 256) }
function Opt($webp, $w, $fps, $target) { $o = [Activator]::CreateInstance($OptT); $o.WebP = $webp; $o.MaxWidth = $w; $o.Fps = $fps; $o.TargetBytes = $target; $o }
function MakeGif($src, $dst, $a, $b, $o) { $G.GetMethod('Run').Invoke($null, [object[]]@([string]$src, [string]$dst, [double]$a, [double]$b, $o, (Probe $src), $null, [Func[bool]]{ $false })) }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
# Animated WebP: "RIFF....WEBP", a VP8X chunk with the animation flag, canvas size (24-bit, minus one), and ANMF frames.
function WebPInfo($p) {
    $b = [IO.File]::ReadAllBytes($p); $s = [Text.Encoding]::ASCII.GetString($b)
    $w = 1 + $b[24] + 256 * $b[25] + 65536 * $b[26]; $h = 1 + $b[27] + 256 * $b[28] + 65536 * $b[29]
    @{ Ok = ($s.Substring(0, 4) -eq 'RIFF' -and $s.Substring(8, 4) -eq 'WEBP' -and $s.Substring(12, 4) -eq 'VP8X' -and ($b[20] -band 2)); W = $w; H = $h; Frames = ([regex]::Matches($s, 'ANMF')).Count }
}
function WaitFor($cond, $ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { if (& $cond) { return $true }; [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }; $false }

$T = Join-Path $env:TEMP ("konbini-gif-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $T | Out-Null
try {
    $DM = $asm.GetType('Konbini.Deps.DepManager'); $dep = $FF.GetProperty('Dep').GetValue($null)
    if (Test-Path "$PSScriptRoot\..\models\ffmpeg.exe") { $DM.GetMethod('InstallFromFile').Invoke($null, @($dep, [string](Resolve-Path "$PSScriptRoot\..\models\ffmpeg.exe"))) }
    else { $DM.GetMethod('EnsureInstalled').Invoke($null, [object[]]@($dep, $null, $null)) }

    $clip = Join-Path $T 'clip ünï.mp4'
    Ff @('-f','lavfi','-i','testsrc2=size=1280x720:rate=30:duration=12','-c:v','libx264','-preset','ultrafast','-y',$clip) 12
    $noisy = Join-Path $T 'noisy.mp4'   # hard to compress: forces the size-target retries
    Ff @('-f','lavfi','-i','testsrc2=size=1280x720:rate=30:duration=6','-vf','noise=alls=40:allf=t','-c:v','libx264','-preset','ultrafast','-crf','10','-y',$noisy) 6
    $portrait = Join-Path $T 'portrait.mp4'
    Ff @('-f','lavfi','-i','testsrc2=size=360x640:rate=30:duration=3','-c:v','libx264','-preset','ultrafast','-y',$portrait) 3

    # ---- GIF basics: size, frame count (3 s at 15 fps), aspect ratio ----
    $out = Join-Path $T 'a.gif'; $r = MakeGif $clip $out 2.0 5.0 (Opt $false 480 15 0); $p = Probe $out; $n = Frames $out
    Check 'GIF 480 wide, 16:9' ($p.Width -eq 480 -and $p.Height -eq 270 -and $r.Width -eq 480 -and $r.Height -eq 270) "$($p.Width)x$($p.Height)"
    Check 'GIF 3 s at 15 fps' ($n -ge 44 -and $n -le 46 -and $r.Fps -eq 15) "$n frames"
    Check 'GIF loops forever' (([IO.File]::ReadAllBytes($out) | Select-Object -First 1000) -join ',' -match '78,69,84,83,67,65,80,69') 'NETSCAPE2.0 block'

    # ---- never enlarged; original size; portrait ----
    $out = Join-Path $T 'orig.gif'; $r = MakeGif $portrait $out 0 1 (Opt $false 800 10 0)
    Check 'portrait not enlarged past 360' ($r.Width -eq 360 -and $r.Height -eq 640) "$($r.Width)x$($r.Height)"

    # ---- WebP: animated, right size, smaller than the GIF ----
    $gif = Join-Path $T 'cmp.gif'; $null = MakeGif $clip $gif 2.0 5.0 (Opt $false 480 15 0)
    $webp = Join-Path $T 'cmp.webp'; $null = MakeGif $clip $webp 2.0 5.0 (Opt $true 480 15 0)
    $wi = WebPInfo $webp
    Check 'WebP animated 480x270' ($wi.Ok -and $wi.W -eq 480 -and $wi.H -eq 270 -and $wi.Frames -ge 44) "$($wi.W)x$($wi.H), $($wi.Frames) frames"
    Check 'WebP smaller than GIF' ((Get-Item $webp).Length -lt (Get-Item $gif).Length) ("{0:N0} KB vs {1:N0} KB" -f ((Get-Item $webp).Length/1KB), ((Get-Item $gif).Length/1KB))

    # ---- size target: retried until under it ----
    $out = Join-Path $T 'target.gif'; $r = MakeGif $noisy $out 0 6 (Opt $false 800 25 (2MB))
    $len = (Get-Item $out).Length
    Check 'GIF under 2 MB target' ($len -le 2MB -and -not $r.MissedTarget -and $r.Attempts -gt 1) ("{0:N2} MB after {1} tries, {2}px {3}fps" -f ($len/1MB), $r.Attempts, $r.Width, $r.Fps)
    Check 'no temp files left' (@(Get-ChildItem $T -Filter '*.try*').Count -eq 0)
    $out = Join-Path $T 'target.webp'; $r = MakeGif $noisy $out 0 6 (Opt $true 800 25 (1MB))
    Check 'WebP under 1 MB target' ((Get-Item $out).Length -le 1MB -and -not $r.MissedTarget) ("{0:N2} MB after {1} tries" -f ((Get-Item $out).Length/1MB), $r.Attempts)

    try { $null = MakeGif $clip (Join-Path $T 'short.gif') 3 3.02 (Opt $false 480 15 0); Check 'too short rejected' $false } catch { Check 'too short rejected' ((Inner $_.Exception).Message -like '*too short*') }

    # ---- the tool: first 5 s selected by default, then made ----
    $asm.GetType('Konbini.Settings').GetMethod('Load').Invoke($null, $null)
    $tool = [Activator]::CreateInstance($asm.GetType('Konbini.VideoToGifTool'))
    $form = New-Object Windows.Forms.Form; $form.Size = New-Object Drawing.Size(1200, 800)
    $panel = $tool.CreateView(); $form.Controls.Add($panel); $form.Show()
    $panel.AddFiles([string[]]@($clip))
    $null = WaitFor { $panel.List.Items.Count -gt 0 -and $panel.List.Items[0].SubItems[3].Text -like '0:00.0*' } 15000
    Check 'tool: first 5 s selected' ($panel.List.Items[0].SubItems[3].Text -like '0:00.0 * 0:05.0 (0:05.0)*') $panel.List.Items[0].SubItems[3].Text
    $null = $panel.StartRun(); $null = WaitFor { -not $panel.Busy } 60000
    $outs = @($panel.LastOutputs)
    Check 'tool: GIF written next to the video' ($outs.Count -eq 1 -and $outs[0] -like '*clip ünï.gif' -and $panel.List.Items[0].SubItems[3].Text -like 'Done*') "$($outs[0]) | $($panel.List.Items[0].SubItems[3].Text)"
    $form.Close(); $null = WaitFor { $false } 300
    Check 'tool: no ffmpeg left' ($FF.GetProperty('RunningCount').GetValue($null) -eq 0)

    $tools = $asm.GetType('Konbini.ToolRegistry').GetMethod('All').Invoke($null, $null)
    $list = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($asm.GetType('Konbini.ITool'))); foreach ($t in $tools) { $list.Add($t) }
    $a = $asm.GetType('Konbini.HomeSuggest').GetMethod('Analyse').Invoke($null, @([string[]]@($clip), $list, [Func[bool]]{ $false }))
    Check 'Home suggests Video to GIF' (@($a.Suggestions | Where-Object { $_.Tool.Name -eq 'Video to GIF' }).Count -eq 1)
} finally {
    Remove-Item -Recurse -Force $T -ErrorAction SilentlyContinue
}
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host "ALL PASS" }

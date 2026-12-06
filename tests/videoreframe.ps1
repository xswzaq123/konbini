# Vertical Reframe tests. Usage: powershell -MTA -NoProfile -ExecutionPolicy Bypass -File tests\videoreframe.ps1
# Needs dist\Konbini.exe built first. -MTA is needed for Find subject (Windows ML). Generates its own clips with ffmpeg.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$FF = $asm.GetType('Konbini.Video.Ffmpeg'); $RF = $asm.GetType('Konbini.Video.Reframe'); $OptT = $asm.GetType('Konbini.Video.ReframeOptions')
$FillT = $asm.GetType('Konbini.Video.ReframeFill')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Probe($p) { $FF.GetMethod('Probe').Invoke($null, @([string]$p)) }
function Ff([string[]]$a, [double]$dur) { $null = $FF.GetMethod('Run').Invoke($null, @([Collections.Generic.IList[string]]$a, $dur, $null, $null)) }
function Opt($aw, $ah, $w, $h, $fill) { $o = [Activator]::CreateInstance($OptT); $o.AspectW = $aw; $o.AspectH = $ah; $o.OutW = $w; $o.OutH = $h; $o.Fill = [Enum]::Parse($FillT, $fill); $o }
function Reframe($src, $dst, $o, $cx, $cy, $a = 0, $b = 1e9) { $null = $RF.GetMethod('Run').Invoke($null, [object[]]@([string]$src, [string]$dst, [double]$a, [double]$b, $o, [double]$cx, [double]$cy, (Probe $src), $null, [Func[bool]]{ $false })) }
function Crop($sw, $sh, $aw, $ah, $cx, $cy) { $RF.GetMethod('CropRect').Invoke($null, @([int]$sw, [int]$sh, [int]$aw, [int]$ah, [double]$cx, [double]$cy)) }
# Colour (R,G,B) of a small block of frame 0 of a video: x,y in 0..1, read from a 32x32 rendering.
function Pixel($p, $x, $y) {
    $raw = Join-Path $T 'px.raw'; Ff @('-i', $p, '-frames:v', '1', '-vf', 'scale=32:32', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-y', $raw) 0
    $b = [IO.File]::ReadAllBytes($raw); $i = ([int]([math]::Min(31, $y * 32)) * 32 + [int]([math]::Min(31, $x * 32))) * 3
    @($b[$i], $b[$i + 1], $b[$i + 2])
}
function IsRed($c) { $c[0] -gt 150 -and $c[2] -lt 90 }
function IsBlue($c) { $c[2] -gt 150 -and $c[0] -lt 90 }
function WaitFor($cond, $ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { if (& $cond) { return $true }; [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }; $false }

$T = Join-Path $env:TEMP ("konbini-rf-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $T | Out-Null
try {
    $DM = $asm.GetType('Konbini.Deps.DepManager'); $dep = $FF.GetProperty('Dep').GetValue($null)
    if (Test-Path "$PSScriptRoot\..\models\ffmpeg.exe") { $DM.GetMethod('InstallFromFile').Invoke($null, @($dep, [string](Resolve-Path "$PSScriptRoot\..\models\ffmpeg.exe"))) }
    else { $DM.GetMethod('EnsureInstalled').Invoke($null, [object[]]@($dep, $null, $null)) }

    # 1920x1080: left half red, right half blue, with sound.
    $lr = Join-Path $T 'left red right blue Ã¼.mp4'
    Ff @('-f','lavfi','-i','color=c=red:size=960x1080:rate=30:duration=3','-f','lavfi','-i','color=c=blue:size=960x1080:rate=30:duration=3',
         '-f','lavfi','-i','sine=duration=3','-filter_complex','[0:v][1:v]hstack[v]','-map','[v]','-map','2:a','-c:v','libx264','-preset','ultrafast','-c:a','aac','-shortest','-y',$lr) 3
    # Portrait 1080x1920: top red, bottom blue.
    $tb = Join-Path $T 'portrait.mp4'
    Ff @('-f','lavfi','-i','color=c=red:size=1080x960:rate=30:duration=2','-f','lavfi','-i','color=c=blue:size=1080x960:rate=30:duration=2',
         '-filter_complex','[0:v][1:v]vstack[v]','-map','[v]','-c:v','libx264','-preset','ultrafast','-y',$tb) 2

    # ---- crop window maths ----
    $r = Crop 1920 1080 9 16 0.5 0.5
    Check 'crop 9:16 of 1080p, centred' ($r.Width -eq 606 -and $r.Height -eq 1080 -and $r.X -eq 656 -and $r.Y -eq 0) "$($r.Width)x$($r.Height) at $($r.X)"
    $l = Crop 1920 1080 9 16 0.0 0.5; $rr = Crop 1920 1080 9 16 1.0 0.5
    Check 'crop clamped to edges' ($l.X -eq 0 -and $rr.X -eq 1314) "left $($l.X), right $($rr.X)"
    $p = Crop 1080 1920 16 9 0.5 0.0
    Check 'portrait to 16:9 crops top/bottom' ($p.Width -eq 1080 -and $p.Height -eq 606 -and $p.Y -eq 0)

    # ---- crop: the chosen side is what's kept ----
    $out = Join-Path $T 'left.mp4'; Reframe $lr $out (Opt 9 16 1080 1920 'Crop') 0.0 0.5; $pr = Probe $out
    Check 'crop output 1080x1920 with sound' ($pr.Width -eq 1080 -and $pr.Height -eq 1920 -and $pr.HasAudio -and [math]::Abs($pr.Duration - 3) -lt 0.15) "$($pr.Width)x$($pr.Height) $($pr.Duration)s"
    Check 'crop left keeps red' (IsRed (Pixel $out 0.5 0.5)) ((Pixel $out 0.5 0.5) -join ',')
    $out = Join-Path $T 'right.mp4'; Reframe $lr $out (Opt 9 16 720 1280 'Crop') 1.0 0.5; $pr = Probe $out
    Check 'crop right keeps blue, 720p' ((IsBlue (Pixel $out 0.5 0.5)) -and $pr.Width -eq 720 -and $pr.Height -eq 1280) "$($pr.Width)x$($pr.Height)"
    $out = Join-Path $T 'top.mp4'; Reframe $tb $out (Opt 16 9 1920 1080 'Crop') 0.5 0.0; $pr = Probe $out
    Check 'portrait to landscape, top kept' ((IsRed (Pixel $out 0.5 0.5)) -and $pr.Width -eq 1920 -and $pr.Height -eq 1080)

    # ---- fit modes: whole picture kept, top filled by blur or black ----
    $out = Join-Path $T 'blur.mp4'; Reframe $lr $out (Opt 9 16 1080 1920 'Blur') 0.5 0.5
    $top = Pixel $out 0.1 0.05; $mid = Pixel $out 0.1 0.5
    Check 'blur: background filled with colour' (($top[0] + $top[2]) -gt 100 -and (IsRed $mid)) "top $($top -join ','), middle-left $($mid -join ',')"
    $out = Join-Path $T 'bars.mp4'; Reframe $lr $out (Opt 1 1 1080 1080 'Bars') 0.5 0.5; $pr = Probe $out
    $top = Pixel $out 0.5 0.05
    Check 'bars: 1:1 with black above' ($pr.Width -eq 1080 -and $pr.Height -eq 1080 -and ($top[0] + $top[1] + $top[2]) -lt 30 -and (IsBlue (Pixel $out 0.9 0.5))) "top $($top -join ',')"
    $out = Join-Path $T 'part.mp4'; Reframe $lr $out (Opt 4 5 1080 1350 'Crop') 0.5 0.5 1.0 2.5; $pr = Probe $out
    Check '4:5 with In/Out' ($pr.Width -eq 1080 -and $pr.Height -eq 1350 -and [math]::Abs($pr.Duration - 1.5) -lt 0.15) "$($pr.Width)x$($pr.Height) $($pr.Duration)s"

    # ---- Find subject: a bright object on the right of a plain frame ----
    $subj = Join-Path $T 'subject.mp4'
    Ff @('-f','lavfi','-i','color=c=0x303030:size=1280x720:rate=30:duration=2','-vf','drawbox=x=900:y=200:w=260:h=360:color=orange:t=fill,drawbox=x=960:y=120:w=140:h=120:color=0xF0C8A0:t=fill',
         '-c:v','libx264','-preset','ultrafast','-y',$subj) 2
    $c = $RF.GetMethod('FindSubject').Invoke($null, [object[]]@([string]$subj, (Probe $subj), [double]0, [double]2, $null))
    Check 'find subject: to the right' ($c -ne $null -and $c[0] -gt 0.6) $(if ($c) { "cx={0:N2} cy={1:N2}" -f $c[0], $c[1] } else { 'none found' })

    # ---- the tool: drag the crop to the far left in the preview, then run ----
    $asm.GetType('Konbini.Settings').GetMethod('Load').Invoke($null, $null)
    $tool = [Activator]::CreateInstance($asm.GetType('Konbini.VerticalReframeTool'))
    $form = New-Object Windows.Forms.Form; $form.Size = New-Object Drawing.Size(1200, 800)
    $panel = $tool.CreateView(); $form.Controls.Add($panel); $form.Show()
    $panel.AddFiles([string[]]@($lr))
    $edT = $asm.GetType('Konbini.TrimEditor')
    function All($c) { $c; foreach ($x in $c.Controls) { All $x } }
    $ed = All $panel | Where-Object { $_.GetType() -eq $edT } | Select-Object -First 1
    $null = WaitFor { $ed.CurrentPath -ne $null } 15000
    $null = WaitFor { $false } 1500
    Check 'tool: list shows centred crop' ($panel.List.Items[0].SubItems[3].Text -like 'Whole video*crop 50% from left') $panel.List.Items[0].SubItems[3].Text
    $bf = [Reflection.BindingFlags]'NonPublic,Instance'
    $view = $edT.GetField('view', $bf).GetValue($ed)
    $vt = $view.GetType()
    $mk = { param($x, $y) New-Object Windows.Forms.MouseEventArgs([Windows.Forms.MouseButtons]::Left, 1, $x, $y, 0) }
    $cxp = [int]($view.Width / 2); $cyp = [int]($view.Height / 2)
    $vt.GetMethod('OnMouseDown', $bf).Invoke($view, [object[]]@((& $mk $cxp $cyp).psobject.BaseObject))
    $vt.GetMethod('OnMouseMove', $bf).Invoke($view, [object[]]@((& $mk ($cxp - 40) $cyp).psobject.BaseObject))
    $vt.GetMethod('OnMouseMove', $bf).Invoke($view, [object[]]@((& $mk 0 $cyp).psobject.BaseObject))
    $vt.GetMethod('OnMouseUp', $bf).Invoke($view, [object[]]@((& $mk 0 $cyp).psobject.BaseObject))
    $null = WaitFor { $false } 300
    Check 'tool: drag moved the crop left' ($ed.CropX -lt 0.2 -and $panel.List.Items[0].SubItems[3].Text -like '*crop 0% from left') ("cx={0:N2} | {1}" -f $ed.CropX, $panel.List.Items[0].SubItems[3].Text)
    Check 'tool: drag did not start playback' (-not $edT.GetField('player', $bf).GetValue($ed).Playing)
    $null = $panel.StartRun(); $null = WaitFor { -not $panel.Busy } 60000
    $outs = @($panel.LastOutputs)
    Check 'tool: output uses the dragged crop' ($outs.Count -eq 1 -and $outs[0] -like '*_9x16.mp4' -and (IsRed (Pixel $outs[0] 0.5 0.5))) "$($outs[0])"
    $form.Close(); $null = WaitFor { $false } 300
    Check 'tool: no ffmpeg left' ($FF.GetProperty('RunningCount').GetValue($null) -eq 0)

    $tools = $asm.GetType('Konbini.ToolRegistry').GetMethod('All').Invoke($null, $null)
    $list = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($asm.GetType('Konbini.ITool'))); foreach ($t in $tools) { $list.Add($t) }
    $a = $asm.GetType('Konbini.HomeSuggest').GetMethod('Analyse').Invoke($null, @([string[]]@($lr), $list, [Func[bool]]{ $false }))
    Check 'Home suggests Vertical Reframe' (@($a.Suggestions | Where-Object { $_.Tool.Name -eq 'Vertical Reframe' }).Count -eq 1)
} finally {
    Remove-Item -Recurse -Force $T -ErrorAction SilentlyContinue
}
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host "ALL PASS" }

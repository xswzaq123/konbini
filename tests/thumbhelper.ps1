# Thumbnail Helper tests. Usage: powershell -MTA -NoProfile -ExecutionPolicy Bypass -File tests\thumbhelper.ps1
# Needs dist\Konbini.exe built first. Uses the embedded Lite background model (CPU or GPU).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$TA = $asm.GetType('Konbini.Thumbs.ThumbAnalyzer'); $TM = $asm.GetType('Konbini.Thumbs.ThumbMaker'); $TV = $asm.GetType('Konbini.ThumbnailHelperView')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
$D = Join-Path $env:TEMP ("konbini-thumb-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $D | Out-Null
$no = [Func[bool]]{ $false }

# Weak: 4:3, dull grey, tiny low-contrast text, small grey subject.
$weak = Join-Path $D 'weak.png'
$b = New-Object Drawing.Bitmap 800, 600; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::FromArgb(128,128,128))
$g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(140,140,140))), 370, 280, 60, 60)
$f = New-Object Drawing.Font('Segoe UI', 10); $g.DrawString('my video about some things', $f, (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(150,150,150))), 20, 20)
$g.Dispose(); $b.Save($weak); $b.Dispose()

# Strong: 16:9, saturated, big bold contrasting text, big subject on the right.
$strong = Join-Path $D 'strong thumb ü.png'
$b = New-Object Drawing.Bitmap 1280, 720; $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'
$g.Clear([Drawing.Color]::FromArgb(20, 90, 200))
$g.FillEllipse([Drawing.Brushes]::OrangeRed, 760, 120, 420, 520)
$f = New-Object Drawing.Font('Arial Black', 90, [Drawing.FontStyle]::Bold); $g.DrawString('I QUIT', $f, [Drawing.Brushes]::Yellow, 40, 230)
$g.Dispose(); $b.Save($strong); $b.Dispose()

$rw = $TA.GetMethod('Analyse').Invoke($null, [object[]]@([string]$weak, $no))
$rs = $TA.GetMethod('Analyse').Invoke($null, [object[]]@([string]$strong, $no))
$probs = @($rw.Checks | Where-Object { "$($_.Level)" -eq 'Problem' } | ForEach-Object { $_.Title })
Check 'weak scores low' ($rw.Score -lt 60) "score $($rw.Score): $($probs -join '; ')"
Check 'weak flags problems' ($probs.Count -ge 2) ''
Check 'strong scores higher' ($rs.Score -gt $rw.Score + 20) "score $($rs.Score) vs $($rw.Score)"
Check 'canvas 1280x720' ($rw.Canvas.Width -eq 1280 -and $rw.Canvas.Height -eq 720) ''
Check 'checks sorted problems first' ("$($rw.Checks[0].Level)" -ne 'Good' -or $probs.Count -eq 0) ''
if ($rs.OcrAvailable) { Check 'OCR reads text' ($rs.Text -match 'QUIT') "'$($rs.Text)'" }

$v = $TM.GetMethod('Make').Invoke($null, [object[]]@($rs, 'BIG NEWS', $no))
Check 'variants with text: 4-6' ($v.Count -ge 4 -and $v.Count -le 6) "$($v.Count): $(($v | ForEach-Object { $_.Name }) -join ', ')"
Check 'variants 1280x720' (@($v | Where-Object { $_.Image.Width -ne 1280 -or $_.Image.Height -ne 720 }).Count -eq 0) ''
$v0 = $TM.GetMethod('Make').Invoke($null, [object[]]@($rw, '', $no))
Check 'variants without text or subject' ($v0.Count -ge 1) "$($v0.Count)"

$out = Join-Path $D 'export.jpg'
$size = $TV.GetMethod('Save').Invoke($null, [object[]]@($v[0].Image, [string]$out))
Check 'export under 2 MB' ($size -le 2MB -and (Test-Path $out)) "$size bytes"
$img = [Drawing.Image]::FromFile($out); Check 'export is 1920x1080' ($img.Width -eq 1920 -and $img.Height -eq 1080) "$($img.Width)x$($img.Height)"; $img.Dispose()
$png = Join-Path $D 'export.png'; [void]$TV.GetMethod('Save').Invoke($null, [object[]]@($v[0].Image, [string]$png))
Check 'png export' ((Test-Path $png)) ''
[Drawing.Bitmap]$noisy = New-Object Drawing.Bitmap 1280, 720; $rnd = New-Object Random 1
$bd = $noisy.LockBits((New-Object Drawing.Rectangle 0,0,1280,720), 'WriteOnly', 'Format32bppArgb'); $bytes = [byte[]]::new(1280*720*4); $rnd.NextBytes($bytes)
for ($i = 3; $i -lt $bytes.Length; $i += 4) { $bytes[$i] = 255 }; [Runtime.InteropServices.Marshal]::Copy($bytes, 0, $bd.Scan0, $bytes.Length); $noisy.UnlockBits($bd)
$size = $TV.GetMethod('Save').Invoke($null, [object[]]@($noisy, [string](Join-Path $D "noise.jpg")))
Check 'noisy export still under 2 MB' ($size -le 2MB) "$size bytes"

foreach ($m in 0,1,2) { foreach ($dk in $true,$false) {
    $mk = $TV.GetMethod('Mock').Invoke($null, [object[]]@($v[0].Image, $m, $dk)); $w = $mk.Width; $mk.Dispose()
    Check "mock mode $m dark=$dk" ($w -ge 168) "${w}px" } }

$SM = $asm.GetType('Konbini.Thumbs.ThumbSamples')
$sa = $SM.GetMethod('Make').Invoke($null, [object[]]@(42, 11)); $sb = $SM.GetMethod('Make').Invoke($null, [object[]]@(42, 11))
Check 'feed samples' ($sa.Count -eq 11 -and @($sa | Where-Object { -not $_.Image -or -not $_.Title }).Count -eq 0) "$($sa.Count)"
Check 'feed samples repeat for a seed' ($sa[3].Title -eq $sb[3].Title) ''
Check 'feed samples vary' (@($sa | ForEach-Object { $_.Title } | Select-Object -Unique).Count -ge 8) ''
$CI = $asm.GetType('Konbini.CardInfo'); $ci = [Activator]::CreateInstance($CI); $ci.Title = 'A very long video title that has to wrap onto a second line and then be cut off with an ellipsis'; $ci.Channel = 'Me'
$card = $TV.GetMethod('Card').Invoke($null, [object[]]@($v[0].Image, 240, $false, $true, $ci)); Check 'card with title' ($card.Width -eq 240 -and $card.Height -gt 135) "$($card.Width)x$($card.Height)"; $card.Dispose()
foreach ($x in $sa + $sb) { $x.Dispose() }
foreach ($x in $v + $v0) { $x.Dispose() }; $rw.Dispose(); $rs.Dispose(); $noisy.Dispose()
Remove-Item $D -Recurse -Force
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'ALL PASSED' }

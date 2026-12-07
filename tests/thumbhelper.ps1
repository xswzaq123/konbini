# Thumbnail Helper tests. Usage: powershell -MTA -NoProfile -ExecutionPolicy Bypass -File tests\thumbhelper.ps1
# Needs dist\Konbini.exe built first. Add -offline to skip the YouTube download check. Uses the embedded Lite background model (CPU or GPU).
param([switch]$offline)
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

# Idea engine: batches from genre looks, variations, text hooks.
$IE = $asm.GetType('Konbini.Thumbs.IdeaEngine'); $SL = $asm.GetType('Konbini.Thumbs.StyleLibrary'); $HK = $asm.GetType('Konbini.Thumbs.Hooks')
$hooks = $HK.GetMethod('From').Invoke($null, [object[]]@([string]'I tried living on $10 for 30 days', [string]''))
Check 'hooks from title' (($hooks -contains '$10?!') -and ($hooks -contains '30 DAYS') -and -not ($hooks -match 'TRIED$')) ($hooks[0..5] -join ' | ')
$pool = New-Object 'System.Collections.Generic.List[Konbini.Thumbs.ThumbStyle]'; $gi = 0
foreach ($gn in $SL.GetField('Genres').GetValue($null)) { $pool.Add($SL.GetMethod('Make').Invoke($null, [object[]]@($gn, [Random]::new($gi++)))) }
Check 'genres' ($pool.Count -ge 12) "$($pool.Count)"
$sw = [Diagnostics.Stopwatch]::StartNew()
$ideas = $IE.GetMethod('Batch').Invoke($null, [object[]]@($rs, $pool.psobject.BaseObject, $hooks.psobject.BaseObject, [string]'', 8, 7, $null))
Check 'batch of 8 ideas, 1280x720' ($ideas.Count -eq 8 -and @($ideas | Where-Object { $_.Image.Width -ne 1280 -or $_.Image.Height -ne 720 }).Count -eq 0) "$($sw.ElapsedMilliseconds) ms"
Check 'ideas use different looks' (@($ideas | ForEach-Object { $_.Style.Genre } | Select-Object -Unique).Count -ge 6) (($ideas | ForEach-Object { $_.Name }) -join '; ')
$again = $IE.GetMethod('Batch').Invoke($null, [object[]]@($rs, $pool.psobject.BaseObject, $hooks.psobject.BaseObject, [string]'', 8, 8, $null))
Check 'another seed gives other ideas' ((($ideas | ForEach-Object { $_.Name }) -join ';') -ne (($again | ForEach-Object { $_.Name }) -join ';')) ''
$own = $IE.GetMethod('Batch').Invoke($null, [object[]]@($rs, $pool.psobject.BaseObject, $hooks.psobject.BaseObject, [string]'MY TEXT', 8, 9, $null))
Check 'own text used in about half' (@($own | Where-Object { $_.Hook -eq 'MY TEXT' }).Count -ge 3) ''
$like = $IE.GetMethod('MoreLike').Invoke($null, [object[]]@($rs, $ideas[0], $hooks.psobject.BaseObject, [string]'', 4, 3, $null))
Check 'more like this keeps the look' ($like.Count -eq 4 -and @($like | Where-Object { $_.Style.Genre -ne $ideas[0].Style.Genre }).Count -eq 0) $ideas[0].Style.Genre
$refStyle = $asm.GetType('Konbini.Thumbs.StyleReader').GetMethod('Read').Invoke($null, [object[]]@($rs.Canvas, [string]'Strong', $no))
Check 'reads a look from an example' ($refStyle.FromReference -and $refStyle.Note.Length -gt 0) $refStyle.Note
$fromRef = $IE.GetMethod('Batch').Invoke($null, [object[]]@($rw, [Konbini.Thumbs.ThumbStyle[]]@($refStyle), $hooks.psobject.BaseObject, [string]'', 3, 1, $null))
Check 'ideas in an example''s look' ($fromRef.Count -eq 3 -and $fromRef[0].Name -like 'Like Strong*') $fromRef[0].Name
foreach ($x in @($ideas) + @($again) + @($own) + @($like) + @($fromRef)) { $x.Dispose() }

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
# ---- feed picks: links, own images, cache ----
$TP = $asm.GetType('Konbini.Thumbs.ThumbPicks'); $TP.GetField('RootOverride').SetValue($null, [string](Join-Path $D 'picks'))
$ids = $TP.GetMethod('ParseIds').Invoke($null, [object[]]@([string]"https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=5`nhttps://youtu.be/jNQXAC9IVRw?si=x youtube.com/shorts/abcdefghijk junk https://example.com/watch?v=short dQw4w9WgXcQ"))
Check 'parse links' (($ids -join ',') -eq 'dQw4w9WgXcQ,jNQXAC9IVRw,abcdefghijk') ($ids -join ',')
$p = $TP.GetMethod('Load').Invoke($null, [object[]]@([string]"file:$weak", $false))
Check 'own image pick is 640x360' ($p.Image.Width -eq 640 -and $p.Image.Height -eq 360 -and $p.Title -eq 'weak') "$($p.Image.Width)x$($p.Image.Height) $($p.Title)"; $p.Dispose()
Check 'missing file pick is skipped' ($null -eq $TP.GetMethod('Load').Invoke($null, [object[]]@([string]"file:$D\nope.png", $false))) ''
Check 'uncached link not downloaded when not allowed' ($null -eq $TP.GetMethod('Load').Invoke($null, [object[]]@([string]'yt:dQw4w9WgXcQ', $false))) ''
$TP.GetMethod('Save').Invoke($null, [object[]]@(,[string[]]@("file:$weak", 'yt:dQw4w9WgXcQ', "file:$weak")))
Check 'picks saved without duplicates' ($TP.GetMethod('Saved').Invoke($null, $null).Count -eq 2) ''
if (-not $offline) {
    foreach ($id in 'dQw4w9WgXcQ', 'jNQXAC9IVRw') {
        try {
            $p = $TP.GetMethod('Load').Invoke($null, [object[]]@([string]"yt:$id", $true))
            Check "download $id" ($p.Image.Width -eq 640 -and (Test-Path (Join-Path $D "picks\yt-$id.jpg"))) "title '$($p.Title)' channel '$($p.Channel)'"; $p.Dispose()
        } catch { Check "download $id" $false $_.Exception.InnerException.Message }
    }
    $p = $TP.GetMethod('Load').Invoke($null, [object[]]@([string]'yt:dQw4w9WgXcQ', $false)); Check 'cached pick loads offline' ($null -ne $p) ''; if ($p) { $p.Dispose() }
}
$TP.GetMethod('Clear').Invoke($null, $null)
Check 'clear removes cache, keeps own images' (@(Get-ChildItem (Join-Path $D 'picks') -Filter 'yt-*').Count -eq 0 -and (Test-Path $weak)) ''
$TP.GetField('RootOverride').SetValue($null, $null)
# ---- Ctrl+Backspace / Ctrl+Delete delete a word in every themed text box ----
$TH = $asm.GetType('Konbini.Theme'); $pn = New-Object Windows.Forms.Panel; $tb = New-Object Windows.Forms.TextBox; $pn.Controls.Add($tb)
$TH.GetMethod('Apply', [type[]]@([Windows.Forms.Control])).Invoke($null, [object[]]@($pn.psobject.BaseObject)); $TH.GetMethod('Apply', [type[]]@([Windows.Forms.Control])).Invoke($null, [object[]]@($pn.psobject.BaseObject))
$onKey = [Windows.Forms.Control].GetMethod('OnKeyDown', [Reflection.BindingFlags]'NonPublic,Instance')
function Key($k) { $e = New-Object Windows.Forms.KeyEventArgs ([Windows.Forms.Keys]::Control -bor $k); $onKey.Invoke($tb, [object[]]@($e.psobject.BaseObject)); $e.SuppressKeyPress }
$tb.Text = 'my big  video!'; $tb.SelectionStart = $tb.Text.Length
$sup = Key 'Back'; Check 'ctrl+backspace deletes punctuation run' ($tb.Text -eq 'my big  video' -and $sup) "'$($tb.Text)'"
[void](Key 'Back'); Check 'ctrl+backspace deletes a word' ($tb.Text -eq 'my big  ') "'$($tb.Text)'"
[void](Key 'Back'); Check 'ctrl+backspace skips spaces then word' ($tb.Text -eq 'my ') "'$($tb.Text)'"
$tb.SelectionStart = 0; [void](Key 'Delete'); Check 'ctrl+delete deletes next word' ($tb.Text -eq '') "'$($tb.Text)'"
$pn.Dispose()
# ---- no input, drop-down or button is cut off by its row, at several widths ----
$form = New-Object Windows.Forms.Form; $form.Width = 1280; $form.Height = 820; $form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point -3000, 0
$view = [Activator]::CreateInstance($TV); $view.Dock = 'Fill'; $form.Controls.Add($view); $form.Show()
function PumpUi($n) { for ($i = 0; $i -lt $n; $i++) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 20 } }
function Clipped($c) {
  $out = @()
  foreach ($k in $c.Controls) {
    if ($k.Visible -and ($k -is [Windows.Forms.TextBox] -or $k -is [Windows.Forms.ComboBox] -or $k -is [Windows.Forms.Button] -or $k.GetType().Name -eq 'FramedInput')) {
      if ($k.Bottom + $k.Margin.Bottom -gt $c.ClientSize.Height -or $k.Top -lt 0 -or $k.Right -gt $c.ClientSize.Width) { $out += "$($k.GetType().Name) '$($k.Text)' $($k.Bounds) in $($c.ClientSize)" }
    }
    if ($k.Visible -and $k.GetType().Name -ne 'FramedInput') { $out += Clipped $k }
  }
  $out
}
foreach ($w in 1600, 1280, 1000, 860) {
  $form.Width = $w; PumpUi 8
  $cl = @(Clipped $view); Check "nothing clipped, empty, width $w" ($cl.Count -eq 0) ($cl -join '; ')
}
$NPI = [Reflection.BindingFlags]'NonPublic,Instance'
$view.Open([string]$strong); for ($i = 0; $i -lt 400 -and -not $TV.GetField('report', $NPI).GetValue($view); $i++) { PumpUi 1 }; PumpUi 20
Check 'view loads the image' ($null -ne $TV.GetField('report', $NPI).GetValue($view)) ''
$TV.GetField('viewMode', $NPI).GetValue($view).SelectedIndex = 3; PumpUi 10
foreach ($w in 1280, 900) {
  $form.Width = $w; PumpUi 8
  $cl = @(Clipped $view); Check "nothing clipped, feed view, width $w" ($cl.Count -eq 0) ($cl -join '; ')
}
$TV.GetField('viewMode', $NPI).GetValue($view).SelectedIndex = 0; PumpUi 10
$vars = $TV.GetField('variants', $NPI).GetValue($view)
Check 'first batch on open' ($vars.Count -eq 8) "$($vars.Count)"
$keep = $vars[2]; $keep.Kept = $true
$TV.GetMethod('MakeVersions', $NPI).Invoke($view, $null); for ($i = 0; $i -lt 200 -and $TV.GetField('variants', $NPI).GetValue($view).Count -ne 9; $i++) { PumpUi 1 }; PumpUi 5
$vars = $TV.GetField('variants', $NPI).GetValue($view)
Check 'new ideas keep kept ones' ($vars.Count -eq 9 -and $vars[0] -eq $keep -and $null -ne $keep.Image) "$($vars.Count)"
$TV.GetMethod('MoreLike', $NPI).Invoke($view, [object[]]@($keep)); for ($i = 0; $i -lt 200 -and $TV.GetField('variants', $NPI).GetValue($view).Count -ne 13; $i++) { PumpUi 1 }; PumpUi 5
$vars = $TV.GetField('variants', $NPI).GetValue($view)
Check 'more like this goes right after it' ($vars.Count -eq 13 -and $vars[1].Style.Genre -eq $keep.Style.Genre) "$($vars.Count)"
foreach ($w in 1280, 900) {
  $form.Width = $w; PumpUi 8
  $cl = @(Clipped $view); Check "nothing clipped, idea board, width $w" ($cl.Count -eq 0) ($cl -join '; ')
}
$form.Close(); $form.Dispose()
foreach ($x in $v + $v0) { $x.Dispose() }; $rw.Dispose(); $rs.Dispose(); $noisy.Dispose()
Remove-Item $D -Recurse -Force
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'ALL PASSED' }

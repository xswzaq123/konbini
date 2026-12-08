# Colour Picker tests. Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tests\colourpicker.ps1
# Needs dist\Konbini.exe built first. Uses a temp folder for the recent colours.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$CU = $asm.GetType('Konbini.Colours.ColourUtil'); $PL = $asm.GetType('Konbini.Colours.Palettes'); $TV = $asm.GetType('Konbini.ColourPickerView')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function C($r, $g, $b) { [Drawing.Color]::FromArgb($r, $g, $b) }
function Hex($c) { $CU.GetMethod('Hex').Invoke($null, [object[]]@([Drawing.Color]$c)) }
function Parse($t) { $CU.GetMethod('Parse').Invoke($null, [object[]]@([string]$t)) }
$D = Join-Path $env:TEMP ("konbini-colour-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $D | Out-Null

# ---- parsing and formats ----
foreach ($t in '#3B82F6', '3b82f6', 'rgb(59, 130, 246)', '59,130,246', 'rgba(59 130 246 / 50%)', 'hsl(217, 91%, 60%)') {
  $c = Parse $t; Check "parse '$t'" ($null -ne $c -and [math]::Abs($c.R - 59) -le 2 -and [math]::Abs($c.G - 130) -le 2 -and [math]::Abs($c.B - 246) -le 2) "$(if ($c) { Hex $c })"
}
Check "parse short hex" ((Hex (Parse '#38f')) -eq '#3388FF') ''
foreach ($t in '#12', 'rgb(300, 0, 0)', 'blue-ish', '', 'hsl(10, 120%, 5%)') { Check "rejects '$t'" ($null -eq (Parse $t)) '' }
$rnd = New-Object Random 5; $worst = 0
for ($i = 0; $i -lt 300; $i++) {
  $c = C $rnd.Next(256) $rnd.Next(256) $rnd.Next(256)
  $a = [object[]]@($c, 0.0, 0.0, 0.0); $CU.GetMethod('ToHsl').Invoke($null, $a)
  $back = $CU.GetMethod('FromHsl').Invoke($null, [object[]]@($a[1], $a[2], $a[3]))
  $worst = [math]::Max($worst, [math]::Max([math]::Abs($back.R - $c.R), [math]::Max([math]::Abs($back.G - $c.G), [math]::Abs($back.B - $c.B))))
}
Check 'HSL round trip' ($worst -le 1) "worst $worst"
$f = $CU.GetMethod('Formats').Invoke($null, [object[]]@((C 59 130 246)))
Check 'formats' (($f | Where-Object { $_.Key -eq 'RGB' }).Value -eq 'rgb(59, 130, 246)' -and ($f | Where-Object { $_.Key -eq 'CMYK' }).Value -eq 'cmyk(76%, 47%, 0%, 4%)') (($f | ForEach-Object { $_.Value }) -join ' | ')
$k = $CU.GetMethod('Contrast').Invoke($null, [object[]]@([Drawing.Color]::Black, [Drawing.Color]::White))
Check 'contrast black/white 21' ([math]::Abs($k - 21) -lt 0.01) "$k"
$k = $CU.GetMethod('Contrast').Invoke($null, [object[]]@((C 118 118 118), [Drawing.Color]::White))
Check 'contrast #767676 on white is AA' ($k -ge 4.5 -and $k -lt 4.6 -and $CU.GetMethod('Grade').Invoke($null, [object[]]@($k)) -eq 'AA') "$k"

# ---- palettes ----
$base = C 59 130 246
$all = $PL.GetMethod('From').Invoke($null, [object[]]@($base))
Check 'rule palettes' ($all.Count -eq 9) (($all | ForEach-Object { $_.Name }) -join ', ')
$comp = $all[0].Colours[1]; $h1 = [object[]]@($base, 0.0, 0.0, 0.0); $h2 = [object[]]@($comp, 0.0, 0.0, 0.0)
$CU.GetMethod('ToHsl').Invoke($null, $h1); $CU.GetMethod('ToHsl').Invoke($null, $h2)
Check 'complementary is opposite' ([math]::Abs((($h2[1] - $h1[1] + 360) % 360) - 180) -lt 2) "$(Hex $comp)"
$sh = $all | Where-Object { $_.Name -like 'Shades*' }
Check 'shades 50-900 include yours' ($sh.Colours.Count -eq 10 -and @($sh.Colours | Where-Object { $_.ToArgb() -eq $base.ToArgb() }).Count -eq 1) ''
$lums = @($sh.Colours | ForEach-Object { $CU.GetMethod('Luminance').Invoke($null, [object[]]@([Drawing.Color]$_)) })
Check 'shades go light to dark' ((@(0..8 | Where-Object { $lums[$_] -lt $lums[$_ + 1] })).Count -eq 0) ''
foreach ($accent in (C 59 130 246), (C 255 230 80), (C 20 20 60)) {
  foreach ($dark in $false, $true) {
    $ui = $PL.GetMethod('UiTheme').Invoke($null, [object[]]@($accent, $dark))
    $bg = $ui.Colours[0]; $tx = $ui.Colours[4]; $ac = $ui.Colours[5]
    $ct = $CU.GetMethod('Contrast').Invoke($null, [object[]]@($tx, $bg)); $ca = $CU.GetMethod('Contrast').Invoke($null, [object[]]@($ac, $bg))
    Check "UI theme $(Hex $accent) dark=$dark readable" ($ct -ge 7 -and $ca -ge 3) ("text {0:0.0}:1, accent {1:0.0}:1" -f $ct, $ca)
  }
}
$i1 = $PL.GetMethod('Ideas').Invoke($null, [object[]]@($base, 1, 3)); $i1b = $PL.GetMethod('Ideas').Invoke($null, [object[]]@($base, 1, 3)); $i2 = $PL.GetMethod('Ideas').Invoke($null, [object[]]@($base, 2, 3))
$sig = { param($l) ($l | ForEach-Object { ($_.Colours | ForEach-Object { Hex $_ }) -join ',' }) -join ';' }
Check 'ideas repeat for a seed' ((& $sig $i1) -eq (& $sig $i1b) -and $i1.Count -eq 3) ''
Check 'ideas change with the seed' ((& $sig $i1) -ne (& $sig $i2)) (($i2 | ForEach-Object { $_.Name }) -join ', ')

# Main colours of an image: half red, a third green, the rest blue.
$b = New-Object Drawing.Bitmap 300, 200; $g = [Drawing.Graphics]::FromImage($b)
$g.FillRectangle((New-Object Drawing.SolidBrush (C 220 30 30)), 0, 0, 150, 200); $g.FillRectangle((New-Object Drawing.SolidBrush (C 30 180 60)), 150, 0, 100, 200); $g.FillRectangle((New-Object Drawing.SolidBrush (C 30 60 220)), 250, 0, 50, 200); $g.Dispose()
$img = $PL.GetMethod('FromImage').Invoke($null, [object[]]@($b.psobject.BaseObject, 6))
$near = { param($c, $r, $gg, $bb) [math]::Abs($c.R - $r) + [math]::Abs($c.G - $gg) + [math]::Abs($c.B - $bb) -lt 30 }
Check 'image palette, most common first' ($img.Colours.Count -ge 3 -and (& $near $img.Colours[0] 220 30 30) -and (& $near $img.Colours[1] 30 180 60) -and (& $near $img.Colours[2] 30 60 220)) (($img.Colours | ForEach-Object { Hex $_ }) -join ' ')
Check 'image palette has no near-duplicates' ($img.Colours.Count -eq 3) "$($img.Colours.Count)"
$b.Dispose()

$ex = { param($p, $fmt) $PL.GetMethod('Export').Invoke($null, [object[]]@($p.psobject.BaseObject, [int]$fmt)) }
Check 'export hex list' ((& $ex $all[0] 0) -match '^#[0-9A-F]{6} #[0-9A-F]{6}$') (& $ex $all[0] 0)
Check 'export CSS variables' ((& $ex $sh 1) -match ':root \{' -and (& $ex $sh 1) -match '--shades-50-900-50: #') ''
$json = & $ex $all[2] 2; Check 'export JSON' (($json | ConvertFrom-Json).Count -eq 3) $json

# ---- the page ----
$TV.GetField('RootOverride').SetValue($null, [string]$D)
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
PumpUi 10
$view.SetColour((C 200 40 120), $true, $true); PumpUi 5
$saved = @(Get-Content (Join-Path $D 'recent-colours.txt') -ErrorAction SilentlyContinue); Check 'recent colours saved' ($saved.Count -ge 1 -and $saved[0] -eq '#C82878') ($saved -join ' ')
$NPI = [Reflection.BindingFlags]'NonPublic,Instance'
Check 'hex box follows' ($TV.GetField('hexBox', $NPI).GetValue($view).Text -eq '#C82878') ''
$TV.GetField('hexBox', $NPI).GetValue($view).Text = 'rgb(10, 20, 30)'; PumpUi 3
Check 'typing a colour applies it' ((Hex $view.Colour) -eq '#0A141E') (Hex $view.Colour)
Check 'palettes shown' ($view.CurrentPalettes().Count -eq 12) "$($view.CurrentPalettes().Count)"
$view.OpenImage([string]'C:\Windows\Web\Screen\img100.jpg'); PumpUi 5
Check 'image adds its palette first' ($view.CurrentPalettes()[0].Name -eq 'From the image') ''
foreach ($w in 1600, 1280, 1000, 860) {
  foreach ($h in 820, 600) {
    $form.Width = $w; $form.Height = $h; PumpUi 8
    $cl = @(Clipped $view); Check "nothing clipped, ${w}x$h" ($cl.Count -eq 0) ($cl -join '; ')
  }
}
$last = Hex $view.Colour; $v2 = [Activator]::CreateInstance($TV)
Check 'recent colours reload' ((Hex $v2.Colour) -eq $last) "$(Hex $v2.Colour) vs $last"
$v2.Dispose()

# Eyedropper: Enter picks the pixel under the pointer; the owner window comes back.
$TE = $asm.GetType('Konbini.ScreenEyedropper')
$timer = New-Object Windows.Forms.Timer; $timer.Interval = 400
# Tick handlers run inside WinForms: any error there pops a dialog on screen, so catch everything, and always close
# the full-screen eyedropper so it can never be left covering the screen.
$script:tickError = $null
$timer.add_Tick({
  foreach ($f in @([Windows.Forms.Application]::OpenForms)) {
    if ($f.GetType().Name -ne 'ScreenEyedropper') { continue }
    $timer.Stop()
    try { $TE.GetMethod('OnKeyDown', $NPI).Invoke($f, [object[]]@([Windows.Forms.KeyEventArgs]::new([Windows.Forms.Keys]::Enter).psobject.BaseObject)) }
    catch { $script:tickError = $_.Exception.InnerException; $f.Close() }
  }
})
$timer.Start()
$picked = $TE.GetMethod('Pick').Invoke($null, [object[]]@($form.psobject.BaseObject)); $timer.Dispose()
Check 'eyedropper picks a colour' ($null -ne $picked -and $null -eq $script:tickError) "$(if ($picked) { Hex $picked })"
Check 'window shown again after picking' ($form.Opacity -eq 1) ''
$form.Close(); $form.Dispose()
# ---- themed colour dialog (replaces the Windows ColorDialog) ----
$CD = $asm.GetType('Konbini.Colours.ColourDialog')
$dlg = [Activator]::CreateInstance($CD, [object[]]@([Nullable[Drawing.Color]](C 10 20 30)))
Check 'dialog starts at the given colour' ((Hex $dlg.Current) -eq '#0A141E') (Hex $dlg.Current)
Check 'dialog accepts hex' ($dlg.SetText('#336699') -and (Hex $dlg.Current) -eq '#336699') (Hex $dlg.Current)
Check 'dialog accepts rgb()' ($dlg.SetText('rgb(255, 0, 128)') -and (Hex $dlg.Current) -eq '#FF0080') (Hex $dlg.Current)
Check 'dialog accepts hsl()' ($dlg.SetText('hsl(120, 100%, 50%)') -and (Hex $dlg.Current) -eq '#00FF00') (Hex $dlg.Current)
Check 'dialog ignores junk' (-not $dlg.SetText('nope') -and (Hex $dlg.Current) -eq '#00FF00') ''
$dlg.Dispose()
$left = Get-ChildItem "$PSScriptRoot\..\src" -Recurse -Filter *.cs | Select-String 'new ColorDialog'
Check 'no Windows ColorDialog left in src' (-not $left) ''
$TV.GetField('RootOverride').SetValue($null, $null)
Remove-Item $D -Recurse -Force
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'ALL PASSED' }

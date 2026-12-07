# Icon Maker tests. Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tests\iconmaker.ps1
# Needs dist\Konbini.exe built first. Works in a temp folder.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$IM = $asm.GetType('Konbini.Icons.IconMaker'); $IO = $asm.GetType('Konbini.Icons.IconOptions'); $TV = $asm.GetType('Konbini.IconMakerView')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
$D = Join-Path $env:TEMP ("konbini-icon-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $D | Out-Null

# A transparent 800x600 logo: an orange disc at (220,120) 360 px wide, with a white triangle.
$logoPath = Join-Path $D 'my logo ü.png'
$b = New-Object Drawing.Bitmap 800, 600, ([Drawing.Imaging.PixelFormat]::Format32bppArgb); $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::Transparent)
$g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255,140,0))), 220, 120, 360, 360); $g.Dispose(); $b.Save($logoPath); $b.Dispose()
$logo = [Drawing.Bitmap]::new($logoPath)
function Opt([hashtable]$h) { $o = [Activator]::CreateInstance($IO); foreach ($k in $h.Keys) { $f = $IO.GetField($k); $v = $h[$k]; if ($k -eq 'Shape') { $v = [Enum]::Parse($f.FieldType, $v) }; $f.SetValue($o, $v) }; $o }
function MakeM($src, $o) { $IM.GetMethod('MakeMaster').Invoke($null, [object[]]@($src, $o)) }
function A($bmp, $x, $y) { $bmp.GetPixel($x, $y).A }

$c = $IM.GetMethod('Content').Invoke($null, [object[]]@($logo))
Check 'trim finds the logo' ([math]::Abs($c.X - 220) -le 2 -and [math]::Abs($c.Width - 360) -le 3 -and [math]::Abs($c.Y - 120) -le 2) "$c"
$m = MakeM $logo (Opt @{})
Check 'master 1024, logo fills it once trimmed' ($m.Width -eq 1024 -and (A $m 512 4) -gt 200 -and (A $m 4 4) -eq 0) "top $(A $m 512 4)"
$m.Dispose()
$m = MakeM $logo (Opt @{ Trim = $false })
Check 'without trim the empty edges stay' ((A $m 512 60) -eq 0) ''; $m.Dispose()
$m = MakeM $logo (Opt @{ Background = [Nullable[Drawing.Color]][Drawing.Color]::Navy; Shape = 'Square' })
Check 'colour background, square: opaque corners' ((A $m 1 1) -eq 255 -and $m.GetPixel(1,1).B -eq 128) ''; $m.Dispose()
$m = MakeM $logo (Opt @{ Background = [Nullable[Drawing.Color]][Drawing.Color]::Navy; Shape = 'Rounded' })
Check 'rounded: corners cut, edges kept' ((A $m 2 2) -eq 0 -and (A $m 512 1) -eq 255 -and (A $m 1 512) -eq 255) ''; $m.Dispose()
$m = MakeM $logo (Opt @{ Background = [Nullable[Drawing.Color]][Drawing.Color]::Navy; Shape = 'Circle' })
Check 'circle: corners transparent, centre opaque' ((A $m 60 60) -eq 0 -and (A $m 512 512) -eq 255 -and (A $m 512 3) -eq 255) ''; $m.Dispose()
$m = MakeM $logo (Opt @{ PaddingPercent = 25 })
Check 'padding leaves space' ((A $m 512 200) -eq 0 -and (A $m 512 300) -gt 200) ''; $m.Dispose()
$m = MakeM $null (Opt @{ Text = 'K'; Background = [Nullable[Drawing.Color]][Drawing.Color]::FromArgb(59,130,246); TextColour = [Drawing.Color]::White })
$white = 0; for ($x = 300; $x -lt 724; $x += 8) { for ($y = 300; $y -lt 724; $y += 8) { $p = $m.GetPixel($x, $y); if ($p.R -gt 240 -and $p.G -gt 240) { $white++ } } }
Check 'letters drawn big in the middle' ($white -gt 400 -and $m.GetPixel(20, 512).B -eq 246) "$white white samples"
$master = MakeM $logo (Opt @{})
foreach ($s in 16, 32, 180, 512) { $sc = $IM.GetMethod('Scale').Invoke($null, [object[]]@($master, $s)); Check "scale $s" ($sc.Width -eq $s -and $sc.Height -eq $s) ''; $sc.Dispose() }
$sc = $IM.GetMethod('Scale').Invoke($null, [object[]]@($master, 32))
Check 'no dark fringe at transparent edges' ($sc.GetPixel(16, 0).R -gt 200 -or $sc.GetPixel(16, 0).A -lt 40) "$($sc.GetPixel(16, 0))"; $sc.Dispose()

# .ico: 7 PNG entries; Windows loads it.
$ico = $IM.GetMethod('Ico').Invoke($null, [object[]]@($master, [int[]]@(16, 24, 32, 48, 64, 128, 256)))
$n = [BitConverter]::ToInt16($ico, 4); $ok = ($n -eq 7 -and [BitConverter]::ToInt16($ico, 2) -eq 1)
for ($i = 0; $i -lt $n; $i++) {
  $e = 6 + 16 * $i; $w = $ico[$e]; if ($w -eq 0) { $w = 256 }; $len = [BitConverter]::ToInt32($ico, $e + 8); $off = [BitConverter]::ToInt32($ico, $e + 12)
  $ms = New-Object IO.MemoryStream (,$ico[$off..($off + $len - 1)]); $img = [Drawing.Image]::FromStream($ms); if ($img.Width -ne $w) { $ok = $false }; $img.Dispose()
}
Check 'ico has 7 PNG sizes' $ok "$n entries, $($ico.Length) bytes"
$icoPath = Join-Path $D 't.ico'; [IO.File]::WriteAllBytes($icoPath, $ico)
$wi = New-Object Drawing.Icon $icoPath, 32, 32; Check 'Windows reads the ico' ($wi.Width -eq 32) ''; $wi.Dispose()

# Everything written to a new folder.
$out = Join-Path $D 'set'
$files = $IM.GetMethod('WriteAll').Invoke($null, [object[]]@($master, [string]$out, $true, $true, $true, [string]'My "Site"', [Drawing.Color]::White, $null))
$names = @($files | ForEach-Object { [IO.Path]::GetFileName($_) })
$want = 'app.ico','favicon.ico','favicon-16x16.png','favicon-32x32.png','apple-touch-icon.png','android-chrome-192x192.png','android-chrome-512x512.png','site.webmanifest','favicon-snippet.html','icon-16.png','icon-1024.png'
Check 'all files written' (@($want | Where-Object { $names -notcontains $_ }).Count -eq 0 -and $names.Count -eq 17) "$($names.Count) files"
$apple = [Drawing.Bitmap]::new((Join-Path $out 'apple-touch-icon.png'))
Check 'apple-touch-icon 180 and opaque' ($apple.Width -eq 180 -and (A $apple 0 0) -eq 255) ''; $apple.Dispose()
$mf = Get-Content (Join-Path $out 'site.webmanifest') -Raw | ConvertFrom-Json
Check 'manifest is valid JSON' ($mf.name -eq 'My "Site"' -and $mf.icons.Count -eq 2) ''
Check 'html snippet' ((Get-Content (Join-Path $out 'favicon-snippet.html') -Raw) -match 'apple-touch-icon') ''
try { $IM.GetMethod('WriteAll').Invoke($null, [object[]]@($master, [string]$out, $true, $false, $false, [string]'x', [Drawing.Color]::White, $null)); Check 'never writes into an existing folder' $false '' }
catch { Check 'never writes into an existing folder' ($_.Exception.InnerException -is [IO.IOException]) '' }
$master.Dispose()

# ---- the page ----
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
$NPI = [Reflection.BindingFlags]'NonPublic,Instance'
PumpUi 5
Check 'nothing to make before a picture' ($null -eq $view.Master -and -not $TV.GetField('makeBtn', $NPI).GetValue($view).Enabled) ''
$TV.GetField('lettersBox', $NPI).GetValue($view).Text = 'Ab'; PumpUi 15
Check 'letters make an icon on a colour' ($null -ne $view.Master -and $TV.GetField('background', $NPI).GetValue($view).SelectedIndex -eq 1) ''
$view.OpenImage([string]$logoPath); PumpUi 10
Check 'picture replaces letters' ($TV.GetField('lettersBox', $NPI).GetValue($view).Text -eq '' -and $null -ne $view.Master) ''
$small = Join-Path $D 'small.png'; $b = New-Object Drawing.Bitmap 64, 64; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::Teal); $g.Dispose(); $b.Save($small); $b.Dispose()
$view.OpenImage([string]$small); PumpUi 10
Check 'warns about a small picture' ($TV.GetField('warning', $NPI).GetValue($view).Text -match 'only 64') $TV.GetField('warning', $NPI).GetValue($view).Text
$view.OpenImage([string]$logoPath); PumpUi 10
$TV.GetMethod('Make', $NPI).Invoke($view, $null); for ($i = 0; $i -lt 300 -and -not (Test-Path (Join-Path $D 'my logo ü icons\favicon.ico')); $i++) { PumpUi 1 }; PumpUi 10
Check 'makes a folder next to the picture' (Test-Path (Join-Path $D 'my logo ü icons\app.ico')) ''
$TV.GetMethod('Make', $NPI).Invoke($view, $null); for ($i = 0; $i -lt 300 -and -not (Test-Path (Join-Path $D 'my logo ü icons (2)\favicon.ico')); $i++) { PumpUi 1 }; PumpUi 10
Check 'second run gets a new folder' (Test-Path (Join-Path $D 'my logo ü icons (2)\app.ico')) ''
foreach ($w in 1600, 1280, 1000, 860) {
  foreach ($h in 820, 600) {
    $form.Width = $w; $form.Height = $h; PumpUi 8
    $cl = @(Clipped $view); Check "nothing clipped, ${w}x$h" ($cl.Count -eq 0) ($cl -join '; ')
  }
}
$form.Close(); $form.Dispose(); $logo.Dispose()
Remove-Item $D -Recurse -Force
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'ALL PASSED' }

# Compress PDF tests. Usage: powershell -MTA -NoProfile -ExecutionPolicy Bypass -File tests\pdfcompress.ps1
# Needs dist\Konbini.exe built first. -MTA is needed to render pages with Windows.Data.Pdf.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$PCm = $asm.GetType('Konbini.Conversion.PdfCompress'); $LvT = $asm.GetType('Konbini.Conversion.PdfCompressLevel')
$PM = $asm.GetType('Konbini.Conversion.PdfMerge'); $PC = $asm.GetType('Konbini.Conversion.PdfConv')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
$L1 = [Text.Encoding]::GetEncoding(28591)
function Zlib([byte[]]$data) { $PCm.GetMethod('Zlib', [Reflection.BindingFlags]'NonPublic,Static').Invoke($null, @(, $data)) }

$T = Join-Path $env:TEMP ("konbini-pdfc-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $T | Out-Null

# A photo-like 2400x1800 picture: smooth gradients plus noise, so it has thousands of colours.
function Photo($w, $h) {
    $b = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [Drawing.Graphics]::FromImage($b)
    $br = New-Object Drawing.Drawing2D.LinearGradientBrush((New-Object Drawing.Point 0, 0), (New-Object Drawing.Point $w, $h), [Drawing.Color]::FromArgb(200, 60, 30), [Drawing.Color]::FromArgb(30, 90, 220))
    $g.FillRectangle($br, 0, 0, $w, $h); $rnd = New-Object Random 1
    for ($i = 0; $i -lt 4000; $i++) { $c = [Drawing.Color]::FromArgb(60, $rnd.Next(256), $rnd.Next(256), $rnd.Next(256)); $pen = New-Object Drawing.SolidBrush $c; $g.FillEllipse($pen, $rnd.Next($w), $rnd.Next($h), $rnd.Next(5, 80), $rnd.Next(5, 80)); $pen.Dispose() }
    $g.Dispose(); $b
}
function RawRgb($bmp) {
    $w = $bmp.Width; $h = $bmp.Height; $bd = $bmp.LockBits((New-Object Drawing.Rectangle 0, 0, $w, $h), 'ReadOnly', 'Format24bppRgb')
    $buf = New-Object byte[] ($bd.Stride * $h); [Runtime.InteropServices.Marshal]::Copy($bd.Scan0, $buf, 0, $buf.Length); $bmp.UnlockBits($bd)
    $out = New-Object byte[] ($w * $h * 3)
    for ($y = 0; $y -lt $h; $y++) { $s = $y * $bd.Stride; $d = $y * $w * 3; for ($x = 0; $x -lt $w; $x++) { $out[$d] = $buf[$s + 2]; $out[$d + 1] = $buf[$s + 1]; $out[$d + 2] = $buf[$s]; $s += 3; $d += 3 } }
    , $out
}
function Jpeg($bmp, $q) {
    $enc = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
    $ps = New-Object Drawing.Imaging.EncoderParameters 1; $ps.Param[0] = New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality), ([long]$q)
    $ms = New-Object IO.MemoryStream; $bmp.Save($ms, $enc, $ps); , $ms.ToArray()
}

# Page 1: raw-Flate photo (2400x1800) + line-art Flate image (1000x1000, 2 colours) + text. Page 2: JPEG photo (q95).
# A bookmark to page 2 and an unused 300 KB object. Content streams are uncompressed.
function MakeTestPdf($path, [switch]$encrypt) {
    $ph = Photo 2400 1800; $flatePhoto = Zlib (RawRgb $ph); $jpg = Jpeg $ph 95; $ph.Dispose()
    $la = New-Object Drawing.Bitmap 1000, 1000, ([Drawing.Imaging.PixelFormat]::Format24bppRgb); $g = [Drawing.Graphics]::FromImage($la); $g.Clear([Drawing.Color]::White)
    for ($i = 0; $i -lt 1000; $i += 50) { $g.DrawLine([Drawing.Pens]::Black, $i, 0, 1000 - $i, 1000) }; $g.Dispose(); $line = Zlib (RawRgb $la); $la.Dispose()
    $c1 = "q 400 0 0 300 50 400 cm /P Do Q q 200 0 0 200 50 150 cm /L Do Q BT /F1 24 Tf 50 100 Td (Konbini compress test) Tj ET " + ('% padding to make this stream worth compressing ' * 20)
    $c2 = "q 500 0 0 375 50 300 cm /J Do Q BT /F1 18 Tf 50 100 Td (Second page) Tj ET " + ('% padding ' * 60)
    $objs = [ordered]@{
        1 = '<< /Type /Catalog /Pages 2 0 R /Outlines 12 0 R >>'
        2 = '<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 612 792] >>'
        3 = '<< /Type /Page /Parent 2 0 R /Contents 5 0 R /Resources << /Font << /F1 9 0 R >> /XObject << /P 7 0 R /L 8 0 R >> >> /Thumb 11 0 R >>'
        4 = '<< /Type /Page /Parent 2 0 R /Contents 6 0 R /Resources << /Font << /F1 9 0 R >> /XObject << /J 10 0 R >> >> >>'
        5 = @("<< /Length $($c1.Length) >>", $L1.GetBytes($c1))
        6 = @("<< /Length $($c2.Length) >>", $L1.GetBytes($c2))
        7 = @("<< /Type /XObject /Subtype /Image /Width 2400 /Height 1800 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length $($flatePhoto.Length) >>", $flatePhoto)
        8 = @("<< /Type /XObject /Subtype /Image /Width 1000 /Height 1000 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /LineArtMarker true /Length $($line.Length) >>", $line)
        9 = '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>'
        10 = @("<< /Type /XObject /Subtype /Image /Width 2400 /Height 1800 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length $($jpg.Length) >>", $jpg)
        11 = @('<< /Width 10 /Height 10 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length 300 >>', [byte[]]::new(300))
        12 = '<< /Type /Outlines /First 13 0 R /Last 13 0 R /Count 1 >>'
        13 = '<< /Title (Chapter two) /Parent 12 0 R /Dest [4 0 R /Fit] >>'
        14 = @("<< /OrphanMarker true /Length 300000 >>", [byte[]]::new(300000))
    }
    $ms = New-Object IO.MemoryStream; $w = { param($s) $bb = $L1.GetBytes($s); $ms.Write($bb, 0, $bb.Length) }
    & $w "%PDF-1.4`n"; $off = @{}
    foreach ($e in $objs.GetEnumerator()) {
        $k = $e.Key; $off[$k] = $ms.Position; $o = $e.Value
        if ($o -is [array]) { & $w "$k 0 obj`n$($o[0])`nstream`n"; $ms.Write($o[1], 0, $o[1].Length); & $w "`nendstream`nendobj`n" } else { & $w "$k 0 obj`n$o`nendobj`n" }
    }
    $x = $ms.Position; & $w "xref`n0 15`n0000000000 65535 f `n"; foreach ($k in 1..14) { & $w ("{0:D10} 00000 n `n" -f $off[$k]) }
    $enc = if ($encrypt) { ' /Encrypt << /Filter /Standard /V 1 /R 2 /O <00> /U <00> /P -4 >>' } else { '' }
    & $w "trailer`n<< /Size 15 /Root 1 0 R /Info << /Title (Test) >>$enc >>`nstartxref`n$x`n%%EOF`n"
    [IO.File]::WriteAllBytes($path, $ms.ToArray())
}

function Compress($src, $dst, $level, $cancel = $false) {
    $c = if ($cancel) { [Func[bool]]{ $true } } else { [Func[bool]]{ $false } }
    $PCm.GetMethod('Run').Invoke($null, [object[]]@([string]$src, [string]$dst, [Enum]::Parse($LvT, $level), $c, $null))
}
function Count($p) { $PM.GetMethod('PageCount').Invoke($null, @([string]$p)) }
function Render($p) { $PC.GetMethod('ToImages').Invoke($null, [object[]]@([string]$p, 'png', [string](Join-Path $T ('r' + [guid]::NewGuid().ToString('N').Substring(0, 6))), 90, [Func[string, string]]{ param($x) $x })) }
function Txt($p) { $L1.GetString([IO.File]::ReadAllBytes($p)) }
function Size($p) { (Get-Item $p).Length }

try {
    $src = Join-Path $T 'report ü.pdf'; MakeTestPdf $src
    Check 'sample renders in Windows' (@(Render $src).Count -eq 2) "$([math]::Round((Size $src) / 1kb)) KB"

    # ---- Recommended ----
    $rec = Join-Path $T 'rec.pdf'; $r = Compress $src $rec 'Recommended'; $txt = Txt $rec
    Check 'recommended: much smaller' ((Size $rec) -lt (Size $src) * 0.4) "$([math]::Round((Size $src) / 1kb)) KB -> $([math]::Round((Size $rec) / 1kb)) KB"
    Check 'recommended: both photos shrunk to 2000 px' ($r.ImagesShrunk -eq 2 -and ([regex]::Matches($txt, '/Width 2000').Count -eq 2)) "shrunk $($r.ImagesShrunk)"
    Check 'recommended: line art left alone' ($txt -match '/LineArtMarker true' -and $txt -match '/Width 1000')
    Check 'recommended: text streams compressed' ($r.StreamsCompressed -ge 2 -and -not $txt.Contains('Konbini compress test')) "compressed $($r.StreamsCompressed)"
    Check 'recommended: bookmark and info kept' ($txt.Contains('/Outlines') -and $txt.Contains('/Info'))
    Check 'recommended: unused object and thumbnail dropped' (-not $txt.Contains('/OrphanMarker') -and -not $txt.Contains('/Thumb'))
    Check 'recommended: Konbini and Windows read it' ((Count $rec) -eq 2 -and @(Render $rec).Count -eq 2)

    # ---- Light: the q95 JPEG is under 3000 px, so it's left alone; the raw photo becomes a JPEG at full size ----
    $lt = Join-Path $T 'light.pdf'; $r = Compress $src $lt 'Light'; $txt = Txt $lt
    Check 'light: only the raw photo re-encoded, full size' ($r.ImagesShrunk -eq 1 -and ([regex]::Matches($txt, '/Width 2400').Count -eq 2) -and (Size $lt) -gt (Size $rec)) "$([math]::Round((Size $lt) / 1kb)) KB"

    # ---- Strong ----
    $st = Join-Path $T 'strong.pdf'; $null = Compress $src $st 'Strong'
    Check 'strong: smaller than recommended' ((Size $st) -lt (Size $rec) -and (Txt $st) -match '/Width 1400') "$([math]::Round((Size $st) / 1kb)) KB"

    # ---- Maximum: pages become images ----
    $mx = Join-Path $T 'max.pdf'; $r = Compress $src $mx 'Pages'; $txt = Txt $mx
    Check 'maximum: 2 image pages, same page size' ($r.Pages -eq 2 -and (Count $mx) -eq 2 -and $txt -match '/MediaBox \[0 0 612 792\]' -and -not $txt.Contains('/Font /F1')) "$([math]::Round((Size $mx) / 1kb)) KB"
    $img = New-Object Drawing.Bitmap (@(Render $mx)[0]); $px = $img.GetPixel([int]($img.Width * 0.3), [int]($img.Height * 0.35)); $img.Dispose()
    Check 'maximum: picture still there' (-not ($px.R -gt 245 -and $px.G -gt 245 -and $px.B -gt 245)) "$($px.R),$($px.G),$($px.B)"

    # ---- errors and cancel ----
    $enc = Join-Path $T 'enc.pdf'; MakeTestPdf $enc -encrypt
    try { Compress $enc (Join-Path $T 'enc-out.pdf') 'Recommended' | Out-Null; Check 'encrypted refused' $false } catch { $m = (Inner $_.Exception).Message; Check 'encrypted refused' ($m -like '*password-protected*') $m }
    try { Compress $src (Join-Path $T 'cancel.pdf') 'Recommended' $true | Out-Null; Check 'cancel throws' $false } catch { Check 'cancel throws' ((Inner $_.Exception) -is [OperationCanceledException]) }

    # Merge PDF still works after the writer refactor, and its output compresses.
    $list = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($asm.GetType('Konbini.Conversion.PdfMergeInput')))
    foreach ($p in $src, $rec) { $i = [Activator]::CreateInstance($asm.GetType('Konbini.Conversion.PdfMergeInput')); $i.Path = $p; $i.Pages = ''; $list.Add($i) }
    $mg = Join-Path $T 'merged.pdf'; $n = $PM.GetMethod('Merge').Invoke($null, [object[]]@($list, [string]$mg, $true, [Func[bool]]{ $false }, $null))
    Check 'merge still works' ($n -eq 4 -and (Count $mg) -eq 4)

    # ---- the tool ----
    $small = Join-Path $T 'tiny.pdf'
    [IO.File]::WriteAllText($small, "%PDF-1.4`n1 0 obj`n<< /Type /Catalog /Pages 2 0 R >>`nendobj`n2 0 obj`n<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>`nendobj`n3 0 obj`n<< /Type /Page /Parent 2 0 R >>`nendobj`ntrailer`n<< /Root 1 0 R >>`n%%EOF`n", $L1)
    $tool = [Activator]::CreateInstance($asm.GetType('Konbini.CompressPdfTool'))
    $form = New-Object Windows.Forms.Form; $form.Width = 1100; $form.Height = 760
    $panel = $tool.CreateView(); $form.Controls.Add($panel); $form.Show()
    $panel.AddFiles([string[]]@($src, $small))
    Check 'tool: automatic suffix' ($panel.Suffix -eq '_compressed') $panel.Suffix
    $panel.StartRun() | Out-Null
    $sw = [Diagnostics.Stopwatch]::StartNew(); while ($panel.Busy -and $sw.ElapsedMilliseconds -lt 60000) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }
    $res = $panel.List.Items | ForEach-Object { $_.SubItems[3].Text }
    Check 'tool: saving reported' ((Test-Path (Join-Path $T 'report ü_compressed.pdf')) -and $res[0] -match '\(.\d+%\)') $res[0]
    Check 'tool: no copy when it can''t shrink' (-not (Test-Path (Join-Path $T 'tiny_compressed.pdf')) -and $res[1] -like 'Already compact*') $res[1]
    Check 'tool: no temp files left' (@(Get-ChildItem $T -Force -Filter '*.konbini-*').Count -eq 0)
    $form.Close()

    # ---- Home offers a one-click Compress for a single PDF ----
    $HS = $asm.GetType('Konbini.HomeSuggest'); $tools = $asm.GetType('Konbini.ToolRegistry').GetMethod('All').Invoke($null, @())
    $an = $HS.GetMethod('Analyse').Invoke($null, [object[]]@([string[]]@($src), $tools, [Func[bool]]{ $false }))
    $s = $an.Suggestions | Where-Object { $_.Tool.Name -eq 'Compress PDF' }
    Check 'home: Compress PDF suggested with a quick button' ($s -and $s.Quick -eq 'Compress') (($an.Suggestions | ForEach-Object { $_.Tool.Name }) -join ', ')
}
finally { Remove-Item $T -Recurse -Force -ErrorAction SilentlyContinue }
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'ALL PASS' }

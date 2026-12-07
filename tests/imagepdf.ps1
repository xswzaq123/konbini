# Image to PDF tests. Usage: powershell -MTA -NoProfile -ExecutionPolicy Bypass -File tests\imagepdf.ps1
# Needs dist\Konbini.exe built first. -MTA is needed to render pages with Windows.Data.Pdf for checking.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$IP = $asm.GetType('Konbini.Conversion.ImagePdf'); $OptT = $asm.GetType('Konbini.Conversion.ImagePdfOptions'); $SizeT = $asm.GetType('Konbini.Conversion.ImagePageSize')
$PM = $asm.GetType('Konbini.Conversion.PdfMerge'); $PC = $asm.GetType('Konbini.Conversion.PdfConv')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
$L1 = [Text.Encoding]::GetEncoding(28591)
$T = Join-Path $env:TEMP ("konbini-ipdf-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $T | Out-Null

function Solid($w, $h, $color) { $b = New-Object Drawing.Bitmap $w, $h; $g = [Drawing.Graphics]::FromImage($b); $g.Clear($color); $g.Dispose(); $b }
function SaveJpeg($bmp, $path, $orientation = 0) {
    if ($orientation) {
        $pi = [Runtime.Serialization.FormatterServices]::GetUninitializedObject([Drawing.Imaging.PropertyItem])
        $pi.Id = 0x0112; $pi.Type = 3; $pi.Len = 2; $pi.Value = [byte[]]@($orientation, 0); $bmp.SetPropertyItem($pi)
    }
    $bmp.Save($path, [Drawing.Imaging.ImageFormat]::Jpeg)
}
function Opts($size = 'A4', $margin = 18) { $o = [Activator]::CreateInstance($OptT); $o.Size = [Enum]::Parse($SizeT, $size); $o.Margin = $margin; $o }
function MakePdf([string[]]$imgs, $dst, $o) { $IP.GetMethod('Write').Invoke($null, [object[]]@([Collections.Generic.IList[string]]$imgs, [string]$dst, $o, [Func[bool]]{ $false }, $null)) }
function Pages($p) { $PM.GetMethod('PageCount').Invoke($null, @([string]$p)) }
function Txt($p) { $L1.GetString([IO.File]::ReadAllBytes($p)) }
# Each page rendered by Windows: size, and colour at the centre and at a corner (margin).
function Look($p) {
    $files = $PC.GetMethod('ToImages').Invoke($null, [object[]]@([string]$p, 'png', [string](Join-Path $T ('r' + [guid]::NewGuid().ToString('N').Substring(0, 6))), 90, [Func[string, string]]{ param($x) $x }))
    $res = @(); foreach ($f in $files) { $b = New-Object Drawing.Bitmap $f; $c = $b.GetPixel([int]($b.Width / 2), [int]($b.Height / 2)); $k = $b.GetPixel(2, 2)
        $res += [pscustomobject]@{ W = $b.Width; H = $b.Height; C = "$($c.R),$($c.G),$($c.B)"; Corner = "$($k.R),$($k.G),$($k.B)" }; $b.Dispose() }
    , $res
}
function Near($rgb, $r, $g, $b) { $v = $rgb -split ','; [math]::Abs($v[0] - $r) -lt 30 -and [math]::Abs($v[1] - $g) -lt 30 -and [math]::Abs($v[2] - $b) -lt 30 }

try {
    $tall = Join-Path $T '01 tall red ü.jpg'; $b = Solid 600 800 ([Drawing.Color]::Red); SaveJpeg $b $tall; $b.Dispose()
    $wide = Join-Path $T '02 wide blue.png'; $b = Solid 1200 600 ([Drawing.Color]::Blue); $b.Save($wide, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    $rot = Join-Path $T '03 rotated.jpg'; $b = Solid 800 600 ([Drawing.Color]::Lime); SaveJpeg $b $rot 6; $b.Dispose()  # 800x600 stored, shown as 600x800
    $alpha = Join-Path $T '04 transparent.png'; $b = New-Object Drawing.Bitmap 400, 400; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::Transparent); $g.FillRectangle([Drawing.Brushes]::Black, 0, 0, 100, 100); $g.Dispose(); $b.Save($alpha, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()

    # ---- layout maths ----
    $pw = [single]0; $ph = [single]0; $r = New-Object Drawing.RectangleF
    $args3 = [object[]]@([int]600, [int]800, (Opts 'A4' 18), $pw, $ph, $r); $null = $IP.GetMethod('Layout').Invoke($null, $args3)
    Check 'layout: tall image on portrait A4, fitted and centred' ([math]::Round($args3[3]) -eq 595 -and [math]::Round($args3[4]) -eq 842 -and [math]::Round($args3[5].Width) -eq 559) "$($args3[3])x$($args3[4]) img $($args3[5].Width)x$($args3[5].Height)"
    $args3 = [object[]]@([int]1200, [int]600, (Opts 'Letter' 0), $pw, $ph, $r); $null = $IP.GetMethod('Layout').Invoke($null, $args3)
    Check 'layout: wide image on landscape Letter, no margin' ($args3[3] -eq 792 -and $args3[4] -eq 612 -and [math]::Round($args3[5].Width) -eq 792) "$($args3[3])x$($args3[4])"
    $args3 = [object[]]@([int]1500, [int]1000, (Opts 'FitImage' 0), $pw, $ph, $r); $null = $IP.GetMethod('Layout').Invoke($null, $args3)
    Check 'layout: same shape as image at 150 dpi' ($args3[3] -eq 720 -and $args3[4] -eq 480) "$($args3[3])x$($args3[4])"

    # ---- building ----
    $out = Join-Path $T 'all.pdf'; MakePdf @($tall, $wide, $rot, $alpha) $out (Opts)
    $pages = Look $out; $txt = Txt $out
    Check 'four pages, Konbini and Windows read them' ((Pages $out) -eq 4 -and $pages.Count -eq 4)
    Check 'pages in order with the right colours' ((Near $pages[0].C 255 0 0) -and (Near $pages[1].C 0 0 255) -and (Near $pages[2].C 0 255 0)) (($pages | ForEach-Object C) -join ' ')
    Check 'page shapes: portrait, landscape, rotated photo portrait' ($pages[0].H -gt $pages[0].W -and $pages[1].W -gt $pages[1].H -and $pages[2].H -gt $pages[2].W)
    Check 'margins are white' ((Near $pages[0].Corner 255 255 255) -and (Near $pages[1].Corner 255 255 255)) "$($pages[0].Corner)"
    Check 'transparent PNG flattened onto white' ((Near $pages[3].C 255 255 255)) $pages[3].C
    $jpg = $L1.GetString([IO.File]::ReadAllBytes($tall))
    Check 'JPEG embedded unchanged' ($txt.Contains($jpg)) "$((Get-Item $tall).Length) bytes"
    Check 'rotated JPEG re-encoded upright (600x800)' ($txt -match '/Width 600 /Height 800 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode' -and -not $txt.Contains($L1.GetString([IO.File]::ReadAllBytes($rot))))
    Check 'flat-colour PNG stored lossless' ([regex]::Matches($txt, '/Filter /FlateDecode').Count -eq 2)

    $fit = Join-Path $T 'fit.pdf'; MakePdf @($wide) $fit (Opts 'FitImage' 0); $p = Look $fit
    Check 'same-shape page has no white edge' ($p[0].W / $p[0].H -eq 2 -and (Near $p[0].Corner 0 0 255)) "$($p[0].W)x$($p[0].H) corner $($p[0].Corner)"

    $bad = Join-Path $T 'broken.png'; [IO.File]::WriteAllBytes($bad, [byte[]](137, 80, 78, 71, 1, 2, 3))
    try { MakePdf @($tall, $bad) (Join-Path $T 'bad.pdf') (Opts); Check 'unreadable image named in error' $false }
    catch { $m = $_.Exception.InnerException.Message; Check 'unreadable image named in error' ($m -like 'broken.png: not a readable image*') $m }

    # ---- the tool ----
    $tool = [Activator]::CreateInstance($asm.GetType('Konbini.ImageToPdfTool'))
    $form = New-Object Windows.Forms.Form; $form.Width = 1100; $form.Height = 760
    $panel = $tool.CreateView(); $form.Controls.Add($panel); $form.Show()
    $panel.AddFiles([string[]]@($tall, $wide, $rot))
    $panel.SortByName(); $panel.List.SelectedItems.Clear(); $panel.List.Items[2].Selected = $true; $null = $panel.MoveSelected(-1)
    Check 'tool: reordered' (([IO.Path]::GetFileName($panel.OrderedFiles[1])) -eq '03 rotated.jpg') (($panel.OrderedFiles | ForEach-Object { [IO.Path]::GetFileName($_) }) -join ', ')
    $panel.StartRun() | Out-Null
    $sw = [Diagnostics.Stopwatch]::StartNew(); while ($panel.Busy -and $sw.ElapsedMilliseconds -lt 30000) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }
    $o1 = Join-Path $T '01 tall red ü.pdf'
    $cols = if (Test-Path $o1) { (Look $o1) | ForEach-Object C } else { @() }
    Check 'tool: one PDF in list order' ($cols.Count -eq 3 -and (Near $cols[0] 255 0 0) -and (Near $cols[1] 0 255 0) -and (Near $cols[2] 0 0 255)) ($cols -join ' ')
    # One PDF per image.
    $cb = $null; function FindCb($c) { foreach ($x in $c.Controls) { if ($x -is [Windows.Forms.CheckBox] -and $x.Text -like 'Combine*') { $script:cb = $x }; FindCb $x } }; FindCb $panel
    $cb.Checked = $false
    $panel.StartRun() | Out-Null
    $sw = [Diagnostics.Stopwatch]::StartNew(); while ($panel.Busy -and $sw.ElapsedMilliseconds -lt 30000) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }
    $made = @(Get-ChildItem $T -Filter '0*.pdf' | ForEach-Object Name)
    Check 'tool: one PDF per image, nothing overwritten' ($made.Count -eq 4 -and $made -contains '01 tall red ü (2).pdf' -and $made -contains '02 wide blue.pdf') ($made -join ', ')
    Check 'tool: no temp files left' (@(Get-ChildItem $T -Force -Filter '*.konbini-*').Count -eq 0)
    $form.Close()

    # ---- Home ----
    $HS = $asm.GetType('Konbini.HomeSuggest'); $tools = $asm.GetType('Konbini.ToolRegistry').GetMethod('All').Invoke($null, @())
    $an = $HS.GetMethod('Analyse').Invoke($null, [object[]]@([string[]]@($tall, $wide), $tools, [Func[bool]]{ $false }))
    Check 'home: images suggest Image to PDF' (@($an.Suggestions | Where-Object { $_.Tool.Name -eq 'Image to PDF' }).Count -eq 1) (($an.Suggestions | ForEach-Object { $_.Tool.Name }) -join ', ')
}
finally { Remove-Item $T -Recurse -Force -ErrorAction SilentlyContinue }
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'ALL PASS' }

# Merge PDF tests. Usage: powershell -MTA -NoProfile -ExecutionPolicy Bypass -File tests\pdfmerge.ps1
# Needs dist\Konbini.exe built first. -MTA is needed to render pages with Windows.Data.Pdf for checking.
# Builds its own PDFs: classic xref, xref stream + object stream (with PNG predictor), damaged offsets, encrypted.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$PM = $asm.GetType('Konbini.Conversion.PdfMerge'); $InT = $asm.GetType('Konbini.Conversion.PdfMergeInput')
$PC = $asm.GetType('Konbini.Conversion.PdfConv')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
$L1 = [Text.Encoding]::GetEncoding(28591)

function Zlib([byte[]]$data) {
    $ms = New-Object IO.MemoryStream; $ms.WriteByte(0x78); $ms.WriteByte(0x9C)
    $ds = New-Object IO.Compression.DeflateStream($ms, [IO.Compression.CompressionMode]::Compress, $true); $ds.Write($data, 0, $data.Length); $ds.Dispose()
    [uint32]$a = 1; [uint32]$b = 0; foreach ($x in $data) { $a = ($a + $x) % 65521; $b = ($b + $a) % 65521 }
    $ad = [uint32]($b * 65536 + $a); foreach ($s in 24, 16, 8, 0) { $ms.WriteByte([byte](($ad -shr $s) -band 255)) }
    $ms.ToArray()
}

# A PDF whose pages are filled with the given colours ("1 0 0" = red), 300x300 pt, MediaBox inherited from the page tree.
# -objStm: catalog, page tree and pages inside an object stream, found through a compressed xref stream (PNG Up predictor).
# -badOffsets: every xref offset is wrong, so the reader has to rebuild by scanning. -encrypt: an /Encrypt entry.
function MakePdf($path, [string[]]$colours, [switch]$objStm, [switch]$badOffsets, [switch]$encrypt) {
    $n = $colours.Count; $objs = @{}
    $kids = (1..$n | ForEach-Object { "$(2 + $_) 0 R" }) -join ' '
    $objs[1] = '<< /Type /Catalog /Pages 2 0 R >>'
    $objs[2] = "<< /Type /Pages /Kids [$kids] /Count $n /MediaBox [0 0 300 300] >>"
    for ($i = 1; $i -le $n; $i++) {
        $objs[2 + $i] = "<< /Type /Page /Parent 2 0 R /Contents $(2 + $n + $i) 0 R /Annots [<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /Dest [$(2 + (($i % $n) + 1)) 0 R /Fit] >>] >>"
        $body = "$($colours[$i-1]) rg 0 0 300 300 re f"
        if ($objStm) { $z = Zlib ($L1.GetBytes($body)); $objs[2 + $n + $i] = @("<< /Length $($z.Length) /Filter /FlateDecode >>", $z) }
        else { $objs[2 + $n + $i] = @("<< /Length $($body.Length) >>", $L1.GetBytes($body)) }
    }
    $ms = New-Object IO.MemoryStream
    $w = { param($s) $bb = $L1.GetBytes($s); $ms.Write($bb, 0, $bb.Length) }
    & $w "%PDF-1.5`n%`xe2`xe3`n"
    $off = @{}; $max = 2 + 2 * $n
    $packed = if ($objStm) { 1..(2 + $n) } else { @() }
    foreach ($k in 1..$max) {
        if ($packed -contains $k) { continue }
        $off[$k] = $ms.Position; $o = $objs[$k]
        if ($o -is [array]) { & $w "$k 0 obj`n$($o[0])`nstream`n"; $ms.Write($o[1], 0, $o[1].Length); & $w "`nendstream`nendobj`n" }
        else { & $w "$k 0 obj`n$o`nendobj`n" }
    }
    $trailerExtra = if ($encrypt) { ' /Encrypt << /Filter /Standard /V 1 /R 2 /O <00> /U <00> /P -4 >>' } else { '' }
    if ($objStm) {
        # Object stream holding objects 1..(2+n).
        $stmNum = $max + 1; $xrefNum = $max + 2
        $head = ''; $bodyS = ''
        foreach ($k in $packed) { $head += "$k $($bodyS.Length) "; $bodyS += $objs[$k] + "`n" }
        $z = Zlib ($L1.GetBytes($head + $bodyS))
        $off[$stmNum] = $ms.Position
        & $w "$stmNum 0 obj`n<< /Type /ObjStm /N $($packed.Count) /First $($head.Length) /Length $($z.Length) /Filter /FlateDecode >>`nstream`n"; $ms.Write($z, 0, $z.Length); & $w "`nendstream`nendobj`n"
        # Xref stream rows: type(1) field2(4) field3(2), PNG Up predictor (filter byte 2 per row).
        $rows = New-Object Collections.Generic.List[byte]; $prev = New-Object byte[] 7
        for ($k = 0; $k -le $xrefNum; $k++) {
            if ($k -eq 0) { $r = [byte[]](0, 0, 0, 0, 0, 255, 255) }
            elseif ($packed -contains $k) { $idx = [array]::IndexOf([int[]]$packed, [int]$k); $r = [byte[]](2, 0, 0, 0, $stmNum, 0, $idx) }
            else { $o = if ($k -eq $xrefNum) { $ms.Position } else { $off[$k] }; $r = [byte[]](1, (($o -shr 24) -band 255), (($o -shr 16) -band 255), (($o -shr 8) -band 255), ($o -band 255), 0, 0) }
            $rows.Add(2); for ($j = 0; $j -lt 7; $j++) { $rows.Add([byte](($r[$j] - $prev[$j] + 256) % 256)) }; $prev = $r
        }
        $z = Zlib ($rows.ToArray()); $xrefAt = $ms.Position
        & $w "$xrefNum 0 obj`n<< /Type /XRef /Size $($xrefNum + 1) /W [1 4 2] /Root 1 0 R$trailerExtra /Filter /FlateDecode /DecodeParms << /Predictor 12 /Columns 7 >> /Length $($z.Length) >>`nstream`n"
        $ms.Write($z, 0, $z.Length); & $w "`nendstream`nendobj`nstartxref`n$xrefAt`n%%EOF`n"
    } else {
        $xrefAt = $ms.Position
        & $w "xref`n0 $($max + 1)`n0000000000 65535 f `n"
        foreach ($k in 1..$max) { $o = if ($badOffsets) { $off[$k] + 7 } else { $off[$k] }; & $w ("{0:D10} 00000 n `n" -f $o) }
        & $w "trailer`n<< /Size $($max + 1) /Root 1 0 R$trailerExtra >>`nstartxref`n$xrefAt`n%%EOF`n"
    }
    [IO.File]::WriteAllBytes($path, $ms.ToArray())
}

function Count($p) { $PM.GetMethod('PageCount').Invoke($null, @([string]$p)) }
function Input($p, $pages = '', $title = $null) { $i = [Activator]::CreateInstance($InT); $i.Path = $p; $i.Pages = $pages; $i.Title = $title; $i }
function Merge($inputs, $out, $marks = $true, $cancel = $false) {
    $list = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($InT)); foreach ($i in $inputs) { $list.Add($i) }
    $c = if ($cancel) { [Func[bool]]{ $true } } else { [Func[bool]]{ $false } }
    $PM.GetMethod('Merge').Invoke($null, [object[]]@($list, [string]$out, [bool]$marks, $c, $null))
}
# Renders every page with Windows and returns each page's centre colour as "r,g,b".
function Colours($p) {
    $base = Join-Path $T ('r' + [guid]::NewGuid().ToString('N').Substring(0, 6))
    $files = $PC.GetMethod('ToImages').Invoke($null, [object[]]@([string]$p, 'png', [string]$base, 90, [Func[string, string]]{ param($x) $x }))
    $res = @(); foreach ($f in $files) { $b = New-Object Drawing.Bitmap $f; $c = $b.GetPixel([int]($b.Width / 2), [int]($b.Height / 2)); $b.Dispose(); $res += "$($c.R),$($c.G),$($c.B)" }
    , $res
}
$RED = '255,0,0'; $GRN = '0,255,0'; $BLU = '0,0,255'; $YEL = '255,255,0'
function Ranges($text, $count) { ($PM.GetMethod('ParseRanges').Invoke($null, @([string]$text, [int]$count)) | ForEach-Object { $_ + 1 }) -join ',' }

$T = Join-Path $env:TEMP ("konbini-pdf-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $T | Out-Null
try {
    $a = Join-Path $T 'a classic ü.pdf'; MakePdf $a @('1 0 0', '0 1 0')
    $b = Join-Path $T 'b objstm.pdf'; MakePdf $b @('0 0 1', '1 1 0', '1 0 0') -objStm
    $c = Join-Path $T 'c damaged.pdf'; MakePdf $c @('1 1 0') -badOffsets
    $e = Join-Path $T 'e encrypted.pdf'; MakePdf $e @('1 0 0') -encrypt
    Check 'sample PDFs render in Windows' (((Colours $a) -join ' ') -eq "$RED $GRN" -and ((Colours $b) -join ' ') -eq "$BLU $YEL $RED") ((Colours $b) -join ' ')

    # ---- reading ----
    Check 'page count: classic xref' ((Count $a) -eq 2)
    Check 'page count: xref stream + object stream' ((Count $b) -eq 3)
    Check 'page count: damaged offsets rebuilt' ((Count $c) -eq 1)
    try { Count $e | Out-Null; Check 'encrypted PDF refused' $false } catch { $m = (Inner $_.Exception).Message; Check 'encrypted PDF refused' ($m -like '*password-protected*') $m }
    $junk = Join-Path $T 'junk.pdf'; [IO.File]::WriteAllText($junk, 'not a pdf')
    try { Count $junk | Out-Null; Check 'non-PDF refused' $false } catch { Check 'non-PDF refused' ((Inner $_.Exception) -is [IO.InvalidDataException]) }

    # ---- page ranges ----
    Check 'ranges: blank = all' ((Ranges '' 3) -eq '1,2,3')
    Check 'ranges: list, open end, en dash' ((Ranges '1-2, 5, 7–' 8) -eq '1,2,5,7,8') (Ranges '1-2, 5, 7–' 8)
    Check 'ranges: backwards and leading dash' ((Ranges '3-1; -2' 3) -eq '3,2,1,1,2')
    try { Ranges '4' 3 | Out-Null; Check 'ranges: missing page refused' $false } catch { $m = (Inner $_.Exception).Message; Check 'ranges: missing page refused' ($m -like '*Page 4 doesn*') $m }
    try { Ranges 'x' 3 | Out-Null; Check 'ranges: junk refused' $false } catch { Check 'ranges: junk refused' ((Inner $_.Exception) -is [FormatException]) }

    # ---- merging ----
    $out = Join-Path $T 'all.pdf'
    $n = Merge @((Input $a '' 'A'), (Input $b '' 'B'), (Input $c '' 'C')) $out
    $cols = Colours $out
    Check 'merge: all pages in order' ($n -eq 6 -and ($cols -join ' ') -eq "$RED $GRN $BLU $YEL $RED $YEL") ($cols -join ' ')
    Check 'merge: re-read by Konbini' ((Count $out) -eq 6)
    $txt = $L1.GetString([IO.File]::ReadAllBytes($out))
    Check 'merge: bookmarks written' ($txt.Contains('/Outlines') -and ([regex]::Matches($txt, '/Title').Count -eq 3))

    $out2 = Join-Path $T 'picked.pdf'
    $n = Merge @((Input $b '3, 1'), (Input $a '2')) $out2 $false
    $cols = Colours $out2
    Check 'merge: chosen pages and order' ($n -eq 3 -and ($cols -join ' ') -eq "$RED $BLU $GRN") ($cols -join ' ')
    $txt = $L1.GetString([IO.File]::ReadAllBytes($out2))
    Check 'merge: no bookmarks when off' (-not $txt.Contains('/Outlines'))
    # Link annotations pointing at pages that weren't picked become null instead of pulling in the whole source.
    Check 'merge: only picked pages copied' ([regex]::Matches($txt, '/Type /Page\b').Count -eq 3)

    $out3 = Join-Path $T 'cancel.pdf'
    try { Merge @((Input $a)) $out3 $true $true | Out-Null; Check 'merge: cancel throws' $false } catch { Check 'merge: cancel throws' ((Inner $_.Exception) -is [OperationCanceledException]) }

    # Real-world PDF (embedded fonts, compressed content), printed by Windows' own "Microsoft Print to PDF".
    $mp = New-Object Drawing.Printing.PrintDocument; $mp.PrinterSettings.PrinterName = 'Microsoft Print to PDF'
    if ($mp.PrinterSettings.IsValid) {
        $ep = Join-Path $T 'printed.pdf'
        $mp.PrinterSettings.PrintToFile = $true; $mp.PrinterSettings.PrintFileName = $ep
        $mp.PrintController = New-Object Drawing.Printing.StandardPrintController
        $script:pg = 0
        $mp.add_PrintPage({ param($s, $ev)
            $f = New-Object Drawing.Font('Segoe UI', 24)
            $ev.Graphics.DrawString("Konbini merge test, page $($script:pg + 1) - üñ", $f, [Drawing.Brushes]::Black, 50, 50); $f.Dispose()
            $script:pg++; $ev.HasMorePages = $script:pg -lt 2 })
        $mp.Print(); $mp.Dispose()
        $sw = [Diagnostics.Stopwatch]::StartNew(); while (-not (Test-Path $ep) -and $sw.ElapsedMilliseconds -lt 20000) { Start-Sleep -m 200 }; Start-Sleep -m 500
        if (Test-Path $ep) {
            $out4 = Join-Path $T 'printed-merged.pdf'
            $n = Merge @((Input $ep), (Input $a '1'), (Input $ep '2')) $out4
            $cols = Colours $out4
            Check 'merge: real PDF from Microsoft Print to PDF' ($n -eq 4 -and (Count $out4) -eq 4 -and $cols[2] -eq $RED -and $cols.Count -eq 4) "$n pages, $([math]::Round((Get-Item $out4).Length / 1kb)) KB"
        } else { Write-Host 'SKIP Microsoft Print to PDF produced nothing' }
    } else { Write-Host 'SKIP Microsoft Print to PDF not available' }

    # ---- the tool ----
    $tool = [Activator]::CreateInstance($asm.GetType('Konbini.MergePdfTool'))
    $form = New-Object Windows.Forms.Form; $form.Width = 1100; $form.Height = 760
    $panel = $tool.CreateView(); $form.Controls.Add($panel); $form.Show()
    $panel.AddFiles([string[]]@($a, $b, $c, $e))
    $ok = $false; $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 15000) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30; if (@($panel.List.Items | Where-Object { $_.SubItems[1].Text -ne '…' }).Count -eq 4) { $ok = $true; break } }
    $descs = $panel.List.Items | ForEach-Object { $_.SubItems[1].Text }
    Check 'tool: page counts shown' ($ok -and $descs[0] -eq '2 pages' -and $descs[1] -eq '3 pages' -and $descs[3] -like 'Can*t merge*password*') ($descs -join ' | ')
    $panel.ClearFiles(); $panel.AddFiles([string[]]@($a, $b, $c))
    $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt 15000 -and @($panel.List.Items | Where-Object { $_.SubItems[1].Text -eq '…' }).Count -gt 0) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }
    # Move b above a, then pick pages 2-3 of b.
    $panel.List.SelectedItems.Clear(); $panel.List.Items[1].Selected = $true
    Check 'tool: move up' ($panel.MoveSelected(-1) -and [IO.Path]::GetFileName($panel.OrderedFiles[0]) -eq 'b objstm.pdf') ($panel.OrderedFiles | ForEach-Object { [IO.Path]::GetFileName($_) })
    Check 'tool: move up at the top does nothing' (-not $panel.MoveSelected(-1))
    [Windows.Forms.Application]::DoEvents()
    $box = $null; function FindBox($ctl) { foreach ($x in $ctl.Controls) { if ($x -is [Windows.Forms.TextBox] -and $x.Width -eq 200) { $script:box = $x }; FindBox $x } }; FindBox $panel
    $box.Text = '2-3'; [Windows.Forms.Application]::DoEvents()
    Check 'tool: range shown in Result' ($panel.List.Items[0].SubItems[3].Text -like 'Using 2 pages*') $panel.List.Items[0].SubItems[3].Text
    Check 'tool: automatic suffix' ($panel.Suffix -eq '_merged')
    $panel.StartRun() | Out-Null
    $sw = [Diagnostics.Stopwatch]::StartNew(); while ($panel.Busy -and $sw.ElapsedMilliseconds -lt 30000) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }
    $outT = Join-Path $T 'b objstm_merged.pdf'
    $cols = if (Test-Path $outT) { Colours $outT } else { @() }
    Check 'tool: merged b(2-3), a, c' (($cols -join ' ') -eq "$YEL $RED $RED $GRN $YEL") ($cols -join ' ')
    Check 'tool: output reported' ($panel.LastOutputs.Count -eq 1 -and $panel.List.Items[0].SubItems[3].Text -eq '✓ Added') $panel.List.Items[0].SubItems[3].Text
    Check 'tool: no temp files left' (@(Get-ChildItem $T -Force -Filter '*.konbini-*').Count -eq 0)
    # Second run doesn't overwrite.
    $panel.StartRun() | Out-Null
    $sw = [Diagnostics.Stopwatch]::StartNew(); while ($panel.Busy -and $sw.ElapsedMilliseconds -lt 30000) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }
    Check 'tool: second run gets a new name' (Test-Path (Join-Path $T 'b objstm_merged (2).pdf'))
    $form.Close()

    # ---- Home suggests it for two or more PDFs only ----
    $HS = $asm.GetType('Konbini.HomeSuggest'); $tools = $asm.GetType('Konbini.ToolRegistry').GetMethod('All').Invoke($null, @())
    $an = $HS.GetMethod('Analyse').Invoke($null, [object[]]@([string[]]@($a, $b), $tools, [Func[bool]]{ $false }))
    Check 'home: two PDFs suggest Merge PDF' ($an.Suggestions[0].Tool.Name -eq 'Merge PDF') (($an.Suggestions | ForEach-Object { $_.Tool.Name }) -join ', ')
    $an = $HS.GetMethod('Analyse').Invoke($null, [object[]]@([string[]]@($a), $tools, [Func[bool]]{ $false }))
    Check 'home: one PDF does not' (-not ($an.Suggestions | Where-Object { $_.Tool.Name -eq 'Merge PDF' }))
}
finally {
    Start-Sleep -m 300; Remove-Item $T -Recurse -Force -ErrorAction SilentlyContinue
}
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'ALL PASS' }

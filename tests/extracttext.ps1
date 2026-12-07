# Extract Text (OCR) tests. Usage: powershell -MTA -NoProfile -ExecutionPolicy Bypass -File tests\extracttext.ps1
# Needs dist\Konbini.exe built first, and at least one Windows OCR language (English ships with most installs).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$OC = $asm.GetType('Konbini.Conversion.Ocr')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
$T = Join-Path $env:TEMP ("konbini-ocr-" + [guid]::NewGuid().ToString('N').Substring(0,8)); New-Item -ItemType Directory $T | Out-Null

# White picture with lines of black text; an empty line in $lines makes a paragraph gap.
function TextImage($path, [string[]]$lines, $w = 1400, $orientation = 0) {
    $h = 120 + 70 * $lines.Count
    $b = New-Object Drawing.Bitmap $w, $h; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::White)
    $g.TextRenderingHint = 'AntiAlias'; $f = New-Object Drawing.Font('Segoe UI', 30)
    $y = 50; foreach ($l in $lines) { if ($l) { $g.DrawString($l, $f, [Drawing.Brushes]::Black, 60, $y) }; $y += 70 }
    $f.Dispose(); $g.Dispose()
    if ($orientation) {
        # Store it turned on its side with an EXIF tag that says "rotate 90° clockwise to view".
        $b.RotateFlip('Rotate270FlipNone')
        $pi = [Runtime.Serialization.FormatterServices]::GetUninitializedObject([Drawing.Imaging.PropertyItem])
        $pi.Id = 0x0112; $pi.Type = 3; $pi.Len = 2; $pi.Value = [byte[]]@($orientation, 0); $b.SetPropertyItem($pi)
        $b.Save($path, [Drawing.Imaging.ImageFormat]::Jpeg)
    } else { $b.Save($path, [Drawing.Imaging.ImageFormat]::Png) }
    $b.Dispose()
}
function Read($p) {
    $eng = $OC.GetMethod('Engine').Invoke($null, @([string]$null))
    $pages = $OC.GetMethod('Read').Invoke($null, [object[]]@([string]$p, $eng, [Func[bool]]{ $false }, $null))
    $OC.GetMethod('Join').Invoke($null, @(, $pages))
}
function Norm($s) { ($s -replace '\s+', ' ').Trim().ToLowerInvariant() }

try {
    $langs = $OC.GetMethod('Languages').Invoke($null, @())
    if ($langs.Count -eq 0) { Write-Host 'SKIP no Windows OCR language installed'; exit 0 }
    Check 'OCR languages listed' ($langs.Count -gt 0) (($langs | ForEach-Object Name) -join ', ')

    $shot = Join-Path $T 'screenshot ü.png'
    TextImage $shot @('Konbini reads this sentence clearly.', 'The second line follows right after.', '', 'A new paragraph starts here.')
    $txt = Read $shot
    Check 'image: words read' ((Norm $txt) -like '*konbini reads this sentence clearly*' -and (Norm $txt) -like '*new paragraph starts here*') ($txt -replace "`r`n", ' / ')
    Check 'image: lines kept, paragraph gap becomes a blank line' ($txt -match "clearly\.?\r\nThe second" -and $txt -match "after\.?\r\n\r\nA new") ($txt -replace "`r`n", ' / ')

    $rot = Join-Path $T 'phone photo.jpg'; TextImage $rot @('Rotated photo of a page.') 1400 6
    Check 'image: EXIF rotation applied before reading' ((Norm (Read $rot)) -like '*rotated photo of a page*') (Read $rot)

    $small = Join-Path $T 'tiny crop.png'; TextImage $small @('Invoice 2041') 420
    Check 'image: small crop enlarged and read' ((Norm (Read $small)) -like '*invoice 2041*') (Read $small)

    $blank = Join-Path $T 'blank.png'; $b = New-Object Drawing.Bitmap 600, 400; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::White); $g.Dispose(); $b.Save($blank); $b.Dispose()
    Check 'image: blank gives no text' ((Read $blank) -eq '')

    $bad = Join-Path $T 'broken.png'; [IO.File]::WriteAllBytes($bad, [byte[]](137, 80, 78, 71, 1, 2, 3))
    try { Read $bad | Out-Null; Check 'image: damaged file refused' $false } catch { $m = (Inner $_.Exception).Message; Check 'image: damaged file refused' ($m -like 'Not a readable image*') $m }

    # Two-page PDF printed by "Microsoft Print to PDF" (real fonts), read by rendering each page.
    $pdf = Join-Path $T 'scan.pdf'
    $mp = New-Object Drawing.Printing.PrintDocument; $mp.PrinterSettings.PrinterName = 'Microsoft Print to PDF'
    if ($mp.PrinterSettings.IsValid) {
        $mp.PrinterSettings.PrintToFile = $true; $mp.PrinterSettings.PrintFileName = $pdf
        $mp.PrintController = New-Object Drawing.Printing.StandardPrintController
        $script:pg = 0
        $mp.add_PrintPage({ param($s, $ev) $f = New-Object Drawing.Font('Segoe UI', 20)
            $ev.Graphics.DrawString($(if ($script:pg -eq 0) { 'Quarterly report first page' } else { 'Closing notes on page two' }), $f, [Drawing.Brushes]::Black, 80, 80); $f.Dispose()
            $script:pg++; $ev.HasMorePages = $script:pg -lt 2 })
        $mp.Print(); $mp.Dispose()
        $sw = [Diagnostics.Stopwatch]::StartNew(); while (-not (Test-Path $pdf) -and $sw.ElapsedMilliseconds -lt 20000) { Start-Sleep -m 200 }; Start-Sleep -m 500
        $txt = Read $pdf
        Check 'pdf: both pages read with page markers' ($txt -match '--- Page 1 ---' -and $txt -match '--- Page 2 ---' -and (Norm $txt) -like '*quarterly report first page*' -and (Norm $txt) -like '*closing notes on page two*') ($txt -replace "`r`n", ' / ')
    } else { Write-Host 'SKIP Microsoft Print to PDF not available'; $pdf = $null }

    # ---- the tool ----
    $tool = [Activator]::CreateInstance($asm.GetType('Konbini.ExtractTextTool'))
    $form = New-Object Windows.Forms.Form; $form.Width = 1200; $form.Height = 800
    $panel = $tool.CreateView(); $form.Controls.Add($panel); $form.Show()
    $files = @($shot, $blank) + $(if ($pdf) { @($pdf) } else { @() })
    $panel.AddFiles([string[]]$files)
    $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt 15000 -and @($panel.List.Items | Where-Object { $_.SubItems[1].Text -eq '…' }).Count -gt 0) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 }
    $descs = $panel.List.Items | ForEach-Object { $_.SubItems[1].Text }
    Check 'tool: images and PDFs accepted and described' ($panel.List.Items.Count -eq $files.Count -and $descs[0] -eq '1400 × 400' -and (-not $pdf -or $descs[2] -eq 'PDF · 2 pages')) ($descs -join ' | ')
    function RunIt { $panel.StartRun() | Out-Null; $sw = [Diagnostics.Stopwatch]::StartNew(); while ($panel.Busy -and $sw.ElapsedMilliseconds -lt 60000) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 30 } }
    RunIt
    $res = $panel.List.Items | ForEach-Object { $_.SubItems[3].Text }
    $out = Join-Path $T 'screenshot ü.txt'
    Check 'tool: .txt written next to the image, UTF-8 with BOM' ((Test-Path $out) -and ([IO.File]::ReadAllBytes($out)[0] -eq 0xEF) -and (Norm ([IO.File]::ReadAllText($out))) -like '*konbini reads*') $res[0]
    Check 'tool: blank image makes no file' ($res[1] -eq 'No text found' -and -not (Test-Path (Join-Path $T 'blank.txt'))) $res[1]
    if ($pdf) { Check 'tool: PDF text file' ((Test-Path (Join-Path $T 'scan.txt')) -and $res[2] -match '^\d+ words') $res[2] }
    # Preview pane shows the selected file's text.
    $panel.List.Items[0].Selected = $true; [Windows.Forms.Application]::DoEvents()
    $tb = $null; function FindTb($c) { foreach ($x in $c.Controls) { if ($x -is [Windows.Forms.TextBox] -and $x.Multiline) { $script:tb = $x }; FindTb $x } }; FindTb $panel
    Check 'tool: preview shows the text' ((Norm $tb.Text) -like '*konbini reads this sentence*') ($tb.Text.Substring(0, [math]::Min(40, $tb.Text.Length)))
    # One text file for everything.
    $rb = $null; function FindRb($c) { foreach ($x in $c.Controls) { if ($x -is [Windows.Forms.RadioButton] -and $x.Text -like 'One*') { $script:rb = $x }; FindRb $x } }; FindRb $panel
    $rb.Checked = $true; RunIt
    $all = Join-Path $T 'Extracted text.txt'; $allTxt = if (Test-Path $all) { [IO.File]::ReadAllText($all) } else { '' }
    Check 'tool: one combined file with a heading per file' ($allTxt -match '===== screenshot ü.png =====' -and $allTxt -match '===== blank.png =====\r\n\(no text found\)') (($allTxt -split "`r`n" | Select-Object -First 2) -join ' / ')
    Check 'tool: nothing overwritten' (Test-Path $out)
    $form.Close()

    # ---- Home ----
    $HS = $asm.GetType('Konbini.HomeSuggest'); $tools = $asm.GetType('Konbini.ToolRegistry').GetMethod('All').Invoke($null, @())
    $an = $HS.GetMethod('Analyse').Invoke($null, [object[]]@([string[]]@($shot), $tools, [Func[bool]]{ $false }))
    $s = $an.Suggestions | Where-Object { $_.Tool.Name -eq 'Extract Text' }
    Check 'home: images offer one-click Get text' ($s -and $s.Quick -eq 'Get text') (($an.Suggestions | ForEach-Object { $_.Tool.Name }) -join ', ')
}
finally { Remove-Item $T -Recurse -Force -ErrorAction SilentlyContinue }
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'ALL PASS' }

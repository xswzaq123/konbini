# Notes workspace: Markdown round-trip, editor typing and undo, vault file operations, search/backlinks,
# and turning the workspace on and off. Uses a temp vault; the real settings file is backed up and restored.
param([string]$shots = '')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe"))
function Pump($ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 } }
$fail = 0
$ShellT = $asm.GetType('Konbini.Shell'); $script:opened = New-Object Collections.ArrayList
$ShellT.GetField('OpenOverride').SetValue($null, [Action[string]]{ param($t) [void]$script:opened.Add($t) })   # tests never start Explorer or a browser
function Check($name, $ok) { if ($ok) { Write-Host "PASS $name" } else { Write-Host "FAIL $name" -ForegroundColor Red; $script:fail++ } }
$NI = [Reflection.BindingFlags]'NonPublic,Instance'
$MD = $asm.GetType('Konbini.Notes.MarkdownIO')
$SettingsT = $asm.GetType('Konbini.Settings')
$utf8 = New-Object Text.UTF8Encoding $false

# ---------- Markdown round-trip ----------
$samples = @(
  "---`ntags: [a, b]`naliases: x`n---`n`n# Title`n`nText with **bold**, *it*, ~~gone~~ and ``code``.`n`n- a`n  - nested`n- [x] done`n`n1. one`n2. two`n`n> quote`n`n``````js`nlet a = 1;`n```````n`n---`n`n<span style=`"color:#dc2626`">red</span> and ==mark== and [[Other note|label]] and [site](https://example.com)`n",
  "Plain line`nsoft wrapped`n`n`n`nAfter blanks`n",
  "| a | b |`n|---|---|`n| 1 | 2 |`n`n``````konbini-kanban`n{""cols"":[]}`n```````n"
)
$i = 0
foreach ($s in $samples) { $i++; $d = $MD::Parse($s); Check "round-trip $i is byte-identical" ($MD::Write($d) -eq $s) }
$d = $MD::Parse("Some <span style=`"color:#dc2626`">red</span> ==hi==")
$b = $d.Blocks[0]
Check "colour span parsed" ($b.Text -eq 'Some red hi' -and $null -ne $b.Styles[5].Fore -and $null -ne $b.Styles[9].Back)
$b.Touch(); Check "edited block writes colour and highlight back" ($MD::Write($d) -match '<span style="color:#dc2626">red</span>' -and $MD::Write($d) -match '==hi==|<mark')

# ---------- editor ----------
$f = New-Object Windows.Forms.Form; $f.Size = '900,600'
$v = [Activator]::CreateInstance($asm.GetType('Konbini.Notes.DocView')); $v.Dock = 'Fill'; $f.Controls.Add($v); $f.Show()
$enter = $v.GetType().GetMethod('EnterKey', $NI)
function T($s) { foreach ($c in $s.ToCharArray()) { $v.InsertText([string]$c) } }
function E { $enter.Invoke($v, @($false)) | Out-Null }
T "# Title"; E; T "Some **bold** and ==hi== and ``x`` text"; E; T "- one"; E; T "two"; E; E; T "[] task"; E; E; T "---"; E; T "end"
$out = $MD::Write($v.Document)
Check "typed Markdown becomes formatting" ($out -eq "# Title`n`nSome **bold** and ==hi== and ``x`` text`n`n- one`n- two`n- [ ] task`n`n---`n`nend`n")
$v.Undo(); Check "undo removes the last typing" (-not ($MD::Write($v.Document) -match 'end'))
$v.Redo(); Check "redo brings it back" ($MD::Write($v.Document) -match 'end')
$v.SelectAll(); $v.ToggleBold(); Check "bold over a selection" ($MD::Write($v.Document) -match '\*\*end\*\*')
$v.PasteMarkdown("pasted **md**")
Check "paste parses Markdown" ($MD::Write($v.Document) -match 'pasted \*\*md\*\*')
$v.Document = $MD::Parse("# A`n`nb`n"); $v.SelectAll(); $v.SetBlockKind([Enum]::Parse($asm.GetType('Konbini.Notes.BlockKind'), 'Bullet'))
Check "block kind change" ($MD::Write($v.Document) -eq "- A`n- b`n")
# Word-like toggles: no selection, bold stays on across typing and Enter until switched off
$v.Document = $MD::Parse("`n"); $v.SelectAll()
$v.ToggleBold(); T "ab"; E; T "c"
Check "bold toggled with no selection stays on across Enter" ($MD::Write($v.Document) -match '\*\*ab\*\*' -and $MD::Write($v.Document) -match '\*\*c\*\*')
Check "bold is reported active" $v.StyleActive([Func[object,bool]]{ param($s) $s.Bold })
$v.ToggleBold(); T "d"
Check "toggling off makes typing plain" ($MD::Write($v.Document) -match '\*\*c\*\*d')
Check "bold is reported inactive" (-not $v.StyleActive([Func[object,bool]]{ param($s) $s.Bold }))
$f.Close()

# ---------- drawings ----------
$DT = $asm.GetType('Konbini.Notes.DrawTool'); $DA = $asm.GetType('Konbini.Notes.DrawAssets'); $BK = $asm.GetType('Konbini.Notes.BlockKind')
$drawMd = @'
Intro

```konbini-drawing
{"v":1,"id":"aaaa1111","width":780,"height":300,"items":[]}
```

After
'@
$withImg = $drawMd -replace '(?s)(```konbini-drawing.*?```)', "`$1`n![](assets/Old-drawing-aaaa1111.svg)"
$p0 = $MD::Parse($drawMd + "`n"); $p1 = $MD::Parse($withImg + "`n")
Check "drawing fence parses as a Drawing block" ($p0.Blocks.Count -eq 3 -and $p0.Blocks[1].Kind.ToString() -eq 'Drawing' -and $p0.Blocks[1].GetModel().Id -eq 'aaaa1111')
Check "drawing round-trips byte-identically" ($MD::Write($p0) -eq ($drawMd + "`n"))
Check "drawing with its picture line round-trips and keeps one block" ($p1.Blocks.Count -eq 3 -and $MD::Write($p1) -eq ($withImg + "`n") -and $p1.Blocks[1].Image -match 'assets/Old')
$bad = $MD::Parse("``````konbini-drawing`nnot json`n``````")
Check "unreadable drawing is kept as it is" ($bad.Blocks[0].GetModel() -eq $null -and $MD::Write($bad) -eq "``````konbini-drawing`nnot json`n``````")

$f = New-Object Windows.Forms.Form; $f.Size = '960,640'
$v = [Activator]::CreateInstance($asm.GetType('Konbini.Notes.DocView')); $v.Dock = 'Fill'; $f.Controls.Add($v); $f.Show(); Pump 200
$v.Document = $MD::Parse($drawMd + "`n")
$areaM = $v.GetType().GetMethod('DrawArea', $NI)
function Area { $areaM.Invoke($v, @($v.Document.Blocks[1])) }
function Mouse($kind, $x, $y) {
  $e = New-Object Windows.Forms.MouseEventArgs ([Windows.Forms.MouseButtons]::Left), 1, ([int]$x), ([int]$y), 0
  $v.GetType().GetMethod("OnMouse$kind", $NI).Invoke($v, [object[]]@($e.psobject.BaseObject)) | Out-Null
}
function Drag($x1, $y1, $x2, $y2) { Mouse 'Down' $x1 $y1; Mouse 'Move' (($x1 + $x2) / 2) (($y1 + $y2) / 2); Mouse 'Move' $x2 $y2; Mouse 'Up' $x2 $y2 }
function Tool($name) { $v.ActiveDrawing.Tool = [Enum]::Parse($DT, $name) }
$a = Area
Mouse 'Down' ($a.X + 50) ($a.Y + 200); Mouse 'Up' ($a.X + 50) ($a.Y + 200)
Check "clicking a drawing opens it for editing" ($v.ActiveDrawing -ne $null -and $v.ActiveDrawing.Tool.ToString() -eq 'Pen')
$c = $v.ActiveDrawing
Drag ($a.X + 120) ($a.Y + 200) ($a.X + 260) ($a.Y + 230)
Check "pen stroke is added and smoothed" ($c.M.Items.Count -eq 1 -and $c.M.Items[0].Type -eq 'stroke' -and $c.M.Items[0].Pts.Count -ge 3)
$dataStroke = $v.Document.Blocks[1].Data
Check "the edit is written to the block" ($dataStroke -match '"t":"stroke"')
$v.Undo()
Check "undo removes the stroke and closes the drawing" ($v.Document.Blocks[1].Data -notmatch 'stroke' -and $v.ActiveDrawing -eq $null)
$v.Redo(); Check "redo brings the stroke back" ($v.Document.Blocks[1].Data -eq $dataStroke)

$v.ActivateDrawing(1, [Enum]::Parse($DT, 'Rect')); $c = $v.ActiveDrawing; $a = Area
Drag ($a.X + 100) ($a.Y + 80) ($a.X + 220) ($a.Y + 150)
Check "rectangle drawn by dragging" ($c.M.Items.Count -eq 2 -and $c.M.Items[1].Type -eq 'rect' -and [math]::Abs($c.M.Items[1].W - 120) -lt 2 -and $c.Tool.ToString() -eq 'Select')
Tool 'Ellipse'; Drag ($a.X + 420) ($a.Y + 80) ($a.X + 540) ($a.Y + 150)
$ra = $c.M.Items[1]; $eb = $c.M.Items[2]
Check "ellipse drawn" ($eb.Type -eq 'ellipse')
Tool 'Arrow'; Drag ($a.X + 160) ($a.Y + 115) ($a.X + 480) ($a.Y + 115)
$ar = $c.M.Items[3]
Check "arrow snaps to the shapes it starts and ends on" ($ar.Type -eq 'arrow' -and $ar.From -eq $ra.Id -and $ar.To -eq $eb.Id)
function Ends($item) { $pa = New-Object Drawing.PointF; $pb = New-Object Drawing.PointF; $c.M.Ends($item, [ref]$pa, [ref]$pb); return @($pa, $pb) }
$before = Ends $ar
Check "arrow ends sit on the shapes' outlines" ([math]::Abs($before[0].X - 220) -lt 2 -and [math]::Abs($before[1].X - 420) -lt 2)
$dataBefore = $v.Document.Blocks[1].Data
$c.Nudge($eb, 0, 60)
$after = Ends $ar
Check "the arrow follows a shape that moves" ($after[1].Y -gt $before[1].Y + 10 -and $ar.To -eq $eb.Id -and $v.Document.Blocks[1].Data -match '"toId"')
$v.Undo(); $m2 = $v.Document.Blocks[1].GetModel()
Check "undo of a drawing edit restores the previous drawing" ($v.Document.Blocks[1].Data -eq $dataBefore -and $m2.Items.Count -eq 4)
$v.Redo()
$v.ActivateDrawing(1, [Enum]::Parse($DT, 'Select')); $c = $v.ActiveDrawing; $a = Area
$ra = $c.M.Items[1]; $eb = $c.M.Items[2]; $ar = $c.M.Items[3]; $y0 = $ra.Y
Drag ($a.X + 160) ($a.Y + 100) ($a.X + 160) ($a.Y + 180)
Check "dragging with Select moves a shape" ([math]::Abs($ra.Y - ($y0 + 80)) -lt 2 -and $c.Selected -eq $ra.Id)
Mouse 'Down' ($a.X + 600) ($a.Y + 250); Mouse 'Up' ($a.X + 600) ($a.Y + 250)
Check "clicking empty space clears the selection" ($c.Selected -eq 0)
Tool 'Text'; Mouse 'Down' ($a.X + 300) ($a.Y + 220); Mouse 'Up' ($a.X + 300) ($a.Y + 220)
foreach ($ch in 'H', 'i') { $v.GetType().GetMethod('OnKeyPress', $NI).Invoke($v, [object[]]@((New-Object Windows.Forms.KeyPressEventArgs ([char]$ch)).psobject.BaseObject)) | Out-Null }
Check "text is typed into a new text item" (@($c.M.Items | Where-Object { $_.Type -eq 'text' -and $_.Text -eq 'Hi' }).Count -eq 1)
$c.FinishText()
$h0 = $c.M.Height; Mouse 'Down' ($a.X + $a.Width / 2) ($a.Y + $a.Height - 4); Mouse 'Move' ($a.X + $a.Width / 2) ($a.Y + $a.Height + 56); Mouse 'Up' ($a.X + $a.Width / 2) ($a.Y + $a.Height + 56)
Check "the bottom handle resizes the canvas height" ($c.M.Height -eq $h0 + 60)
$eraseCount = $c.M.Items.Count; Tool 'Eraser'; Mouse 'Down' ($a.X + 160) ($a.Y + 180); Mouse 'Up' ($a.X + 160) ($a.Y + 180)
Check "eraser removes an item and the arrow keeps its end" ($c.M.Items.Count -eq $eraseCount - 1 -and $ar.From -eq 0 -and $ar.To -eq $eb.Id)
$esc = New-Object Windows.Forms.KeyEventArgs ([Windows.Forms.Keys]::Escape)
$v.GetType().GetMethod('OnKeyDown', $NI).Invoke($v, [object[]]@($esc.psobject.BaseObject)) | Out-Null
Check "Esc leaves the drawing" ($v.ActiveDrawing -eq $null)
$script:drawDoc = $v.Document
$jsonText = $MD::Write($v.Document)
$m3 = $MD::Parse($jsonText)
Check "edited drawing survives a write and re-read" ($MD::Write($m3) -eq $jsonText -and $m3.Blocks[1].GetModel().Items.Count -eq $eraseCount - 1 -and @($m3.Blocks[1].GetModel().Items | Where-Object { $_.Type -eq 'arrow' }).Count -eq 1)
$v.Document = $MD::Parse("hello`n")
$v.InsertDrawing()
Check "Insert drawing adds a drawing and opens it" ($v.Document.Blocks.Count -eq 3 -and $v.Document.Blocks[1].Kind.ToString() -eq 'Drawing' -and $v.Document.Blocks[2].Kind.ToString() -eq 'Paragraph' -and $v.ActiveDrawing -ne $null)
$v.Document = $MD::Parse("`n"); $v.InsertText('/')
Check "typing / on an empty line keeps the slash until a choice is made" ($v.Document.Blocks[0].Text -eq '/')
$f.Close()


# ---------- kanban boards ----------
$KM = $asm.GetType('Konbini.Notes.KanbanModel'); $DVT = $asm.GetType('Konbini.Notes.DocView'); $KD = $asm.GetType('Konbini.Notes.KanbanCardDialog')
$KM.GetField('TodayOverride').SetValue($null, [Nullable[datetime]][datetime]'2026-12-10')
$confirmAnswer = $true
$DVT.GetField('KanbanConfirm').SetValue($null, [Func[string, bool]]{ param($q) $script:confirmAnswer })
$kbBody = @'
## To do
- [ ] Write the release notes #blue @2026-12-20
  Draft the highlights first, then the fixes.
  - [x] Collect commits
  - [ ] Group by area
## Doing
- [ ] Fix the overdue bug #red @2026-12-01
- [ ] Design the icon #purple
## Done
- [x] Ship version 1.2 #green
'@.Replace("`r", '')
$kbMd = "Intro`n`n``````konbini-kanban`n$kbBody`n```````n`nAfter`n"
$kd0 = $MD::Parse($kbMd)
Check "kanban fence parses as a Kanban block" ($kd0.Blocks.Count -eq 3 -and $kd0.Blocks[1].Kind.ToString() -eq 'Kanban' -and $kd0.Blocks[1].GetBoard().Cols.Count -eq 3)
Check "unedited board round-trips byte-identically" ($MD::Write($kd0) -eq $kbMd)
$bd = $kd0.Blocks[1].GetBoard()
$c0 = $bd.Cols[0].Cards[0]
Check "card fields parsed (label, due, notes, checklist, done)" ($c0.Title -eq 'Write the release notes' -and $c0.Label -eq 'blue' -and $c0.Due -eq '2026-12-20' -and $c0.Notes -eq 'Draft the highlights first, then the fixes.' -and $c0.Items.Count -eq 2 -and $c0.Items[0].Done -and -not $c0.Items[1].Done -and $bd.Cols[2].Cards[0].Done)
Check "an unedited board writes back as the same Markdown" ($bd.ToText() -eq $kbBody)
# hand-written, sloppy boards
$hw = $KM::Parse("### Ideas`n`n* [X] Done thing  #Gray   @2026-01-05`n`n- Plain bullet card`n`tnote with a tab`n- [ ] Bad date @2026-13-40 #nocolour`n## Second`n")
Check "tolerant parse: odd bullets, case, blank lines, tabs" ($hw.Cols.Count -eq 2 -and $hw.Cols[0].Name -eq 'Ideas' -and $hw.Cols[0].Cards.Count -eq 3 -and $hw.Cols[0].Cards[0].Done -and $hw.Cols[0].Cards[0].Label -eq 'grey' -and $hw.Cols[0].Cards[0].Due -eq '2026-01-05' -and $hw.Cols[0].Cards[1].Notes -eq 'note with a tab')
Check "invalid date and unknown label stay in the title" ($hw.Cols[0].Cards[2].Title -eq 'Bad date @2026-13-40 #nocolour' -and $hw.Cols[0].Cards[2].Due -eq '' -and $hw.Cols[0].Cards[2].Label -eq '')
Check "an empty board is a board with no columns" ($KM::Parse('') -ne $null -and $KM::Parse('').Cols.Count -eq 0)
$notBoard = "``````konbini-kanban`nnot a board at all`n``````"
$nb = $MD::Parse($notBoard)
Check "text that isn't a board stays Raw and untouched" ($nb.Blocks[0].Kind.ToString() -eq 'Raw' -and $MD::Write($nb) -eq $notBoard)
$jsonOld = $MD::Parse("``````konbini-kanban`n{`"cols`":[]}`n``````")
Check "old JSON boards stay Raw" ($jsonOld.Blocks[0].Kind.ToString() -eq 'Raw')

# overdue logic
$cOver = New-Object ($asm.GetType('Konbini.Notes.KCard')); $cOver.Due = '2026-12-09'
$today = [datetime]'2026-12-10'
$ov1 = $cOver.IsOverdue($today); $cOver.Done = $true; $ov2 = $cOver.IsOverdue($today); $cOver.Done = $false; $cOver.Due = '2026-12-10'; $ov3 = $cOver.IsOverdue($today); $cOver.Due = '2027-01-01'; $ov4 = $cOver.IsOverdue($today); $cOver.Due = ''; $ov5 = $cOver.IsOverdue($today)
Check "overdue only when past due and not done" ($ov1 -and -not $ov2 -and -not $ov3 -and -not $ov4 -and -not $ov5)
Check "due date validation" ($KD::ValidDue('') -and $KD::ValidDue('2026-02-28') -and -not $KD::ValidDue('2026-02-30') -and -not $KD::ValidDue('28/02/2026') -and -not $KD::ValidDue('2026-2-3'))

# editing in a DocView (one undo step each)
$f = New-Object Windows.Forms.Form; $f.Size = '1100,720'
$v = [Activator]::CreateInstance($DVT); $v.Dock = 'Fill'; $f.Controls.Add($v); $f.Show(); Pump 200
$v.Document = $MD::Parse($kbMd)
$v.KanbanMoveCard(1, 0, 0, 1, 1)
$m1 = $v.Board(1)
Check "move a card between columns" ($m1.Cols[0].Cards.Count -eq 0 -and $m1.Cols[1].Cards.Count -eq 3 -and $m1.Cols[1].Cards[1].Title -eq 'Write the release notes')
$v.Undo()
Check "undo puts the card back (one step)" ($v.Board(1).Cols[0].Cards.Count -eq 1 -and $MD::Write($v.Document) -eq $kbMd.Replace("`n  - [x] Collect commits", "`n  - [x] Collect commits"))
$v.KanbanMoveCard(1, 1, 1, 1, 0)
Check "reorder inside a column" ($v.Board(1).Cols[1].Cards[0].Title -eq 'Design the icon')
$v.KanbanMoveCard(1, 1, 0, 1, 2)
Check "move to the end of the same column" ($v.Board(1).Cols[1].Cards[1].Title -eq 'Design the icon')
$v.Undo(); $v.Undo()
$v.KanbanAddColumn(1, 'Blocked')
Check "add a column" ($v.Board(1).Cols.Count -eq 4 -and $v.Board(1).Cols[3].Name -eq 'Blocked')
$v.KanbanRenameColumn(1, 3, 'On hold')
Check "rename a column" ($v.Board(1).Cols[3].Name -eq 'On hold')
$v.KanbanMoveColumn(1, 3, 0)
Check "move a column to the front" ($v.Board(1).Cols[0].Name -eq 'On hold' -and $v.Board(1).Cols[1].Name -eq 'To do')
$script:confirmAnswer = $false
$kept = $v.KanbanDeleteColumn(1, 1)
Check "delete a column with cards asks first; No keeps it" ((-not $kept) -and $v.Board(1).Cols.Count -eq 4)
$script:confirmAnswer = $true
$null = $v.KanbanDeleteColumn(1, 1)
Check "delete a column with cards (confirmed)" ($v.Board(1).Cols.Count -eq 3 -and $v.Board(1).Cols[1].Name -eq 'Doing')
$null = $v.KanbanDeleteColumn(1, 0)
Check "an empty column is deleted without asking" ($v.Board(1).Cols.Count -eq 2)
$v.Undo()
Check "undo restores a deleted column" ($v.Board(1).Cols.Count -eq 3 -and $v.Board(1).Cols[0].Name -eq 'On hold')
$v.Document = $MD::Parse($kbMd)
$v.KanbanAddCard(1, 2, 'New one')
Check "an edited board writes the expected Markdown" ($MD::Write($v.Document) -eq $kbMd.Replace("- [x] Ship version 1.2 #green`n", "- [x] Ship version 1.2 #green`n- [ ] New one`n"))
$edited = $v.Board(1).Cols[1].Cards[0].Clone(); $edited.Done = $true; $edited.Notes = "line one`nline two"; $edited.Items.Add((New-Object ($asm.GetType('Konbini.Notes.KCheck')) -Property @{ Text = 'extra'; Done = $true }))
$v.KanbanSetCard(1, 1, 0, $edited)
$re = $MD::Parse($MD::Write($v.Document)).Blocks[1].GetBoard().Cols[1].Cards[0]
Check "edited card survives write and re-read" ($re.Done -and $re.Notes -eq "line one`nline two" -and $re.Items.Count -eq 1 -and $re.Label -eq 'red' -and $re.Due -eq '2026-12-01')
$v.KanbanDeleteCard(1, 1, 0)
Check "delete a card" ($v.Board(1).Cols[1].Cards.Count -eq 1)

# drag with the mouse (card to another column)
$v.Document = $MD::Parse($kbMd)
$bkb = $v.Document.Blocks[1]
$LM = $DVT.GetMethod('L', $NI); $KO = $DVT.GetMethod('KOrigin', $NI)
function MouseEv($btn, $x, $y) { New-Object Windows.Forms.MouseEventArgs($btn, 1, $x, $y, 0) }
function Fire($name, $ev) { $DVT.GetMethod($name, $NI).Invoke($v, [object[]]@($ev.psobject.BaseObject)) | Out-Null }
$lay = $LM.Invoke($v, @(1)).Kan; $o = $KO.Invoke($v, @(1))
$src = $lay.Cols[1].Cards[0].Rect; $dst = $lay.Cols[2].Rect
$sx = $o.X + $src.X + 20; $sy = $o.Y + $src.Y + 15
$dx = $o.X + $dst.X + 40; $dy = $o.Y + $dst.Y + $dst.Height - 10
Fire 'OnMouseDown' (MouseEv 'Left' $sx $sy)
Fire 'OnMouseMove' (MouseEv 'Left' ($sx + 10) ($sy + 10))
Fire 'OnMouseMove' (MouseEv 'Left' $dx $dy)
Check "dragging shows a drop target" ($v.BoardDragging)
Fire 'OnMouseUp' (MouseEv 'Left' $dx $dy)
Check "dropping a card moves it to the other column" ((-not $v.BoardDragging) -and $v.Board(1).Cols[1].Cards.Count -eq 1 -and $v.Board(1).Cols[2].Cards.Count -eq 2 -and $v.Board(1).Cols[2].Cards[1].Title -eq 'Fix the overdue bug')
$v.Undo()
Check "undo of the drag restores the board" ($MD::Write($v.Document) -eq $kbMd)
# column drag by its header
$lay = $LM.Invoke($v, @(1)).Kan
$h0 = $lay.Cols[0].Header; $r2 = $lay.Cols[2].Rect
$hx = $o.X + $h0.X + 30; $hy = $o.Y + $h0.Y + 10
Fire 'OnMouseDown' (MouseEv 'Left' $hx $hy)
Fire 'OnMouseMove' (MouseEv 'Left' ($hx + 20) $hy)
Fire 'OnMouseMove' (MouseEv 'Left' ($o.X + $r2.Right - 5) $hy)
Fire 'OnMouseUp' (MouseEv 'Left' ($o.X + $r2.Right - 5) $hy)
Check "dragging a column header reorders columns" ($v.Board(1).Cols[2].Name -eq 'To do' -and $v.Board(1).Cols[0].Name -eq 'Doing')
$v.Undo()

# inline add (Enter adds and stays open, Esc cancels)
$DVT.GetMethod('KanbanBeginAddCard', $NI).Invoke($v, @(1, 0))
$tb = $DVT.GetField('kbEdit', $NI).GetValue($v)
Check "Add card opens an inline box" ($tb -ne $null -and $tb.Visible)
$tb.Text = 'Typed card'
$DVT.GetMethod('KbKeyDown', $NI).Invoke($v, @($tb, ([Windows.Forms.KeyEventArgs][Windows.Forms.Keys]'Return')))
Check "Enter adds the card and keeps the box" ($v.Board(1).Cols[0].Cards[-1].Title -eq 'Typed card' -and $DVT.GetField('kbEdit', $NI).GetValue($v) -ne $null)
$tb = $DVT.GetField('kbEdit', $NI).GetValue($v)
$tb.Text = 'discard me'
$DVT.GetMethod('KbKeyDown', $NI).Invoke($v, @($tb, ([Windows.Forms.KeyEventArgs][Windows.Forms.Keys]'Escape')))
Check "Esc cancels without adding" ($DVT.GetField('kbEdit', $NI).GetValue($v) -eq $null -and $v.Board(1).Cols[0].Cards.Count -eq 2)
$DVT.GetMethod('KanbanBeginRename', $NI).Invoke($v, @(1, 1))
$tb = $DVT.GetField('kbEdit', $NI).GetValue($v); $tb.Text = 'In progress'
$DVT.GetMethod('KbKeyDown', $NI).Invoke($v, @($tb, ([Windows.Forms.KeyEventArgs][Windows.Forms.Keys]'Return')))
Check "renaming a column inline" ($v.Board(1).Cols[1].Name -eq 'In progress' -and $DVT.GetField('kbEdit', $NI).GetValue($v) -eq $null)

# layout: columns wrap, never wider than the page
$v.Document = $MD::Parse("``````konbini-kanban`n## A`n## B`n## C`n## D`n## E`n```````n")
$f.Size = '1300,700'; Pump 200
$wide = $LM.Invoke($v, @(0)).Kan
$f.Size = '600,700'; Pump 200
$narrow = $LM.Invoke($v, @(0)).Kan
$fits = $true; foreach ($c in $narrow.Cols) { if ($c.Rect.Right -gt $narrow.Width -or $c.Rect.Width -lt 200) { $fits = $false } }
Check "a sole board uses the full page width" ($v.ClientSize.Width - 24 -eq $narrow.Width)
Check "columns wrap onto more rows when narrow (never scroll sideways)" ($wide.PerRow -ge 5 -and $narrow.PerRow -lt $wide.PerRow -and $narrow.PerRow -ge 1 -and $narrow.Height -gt $wide.Height -and $fits -and -not $v.HorizontalScroll.Visible)
$f.Size = '300,700'; Pump 200
$tiny = $LM.Invoke($v, @(0)).Kan
Check "a very narrow page shows one column per row" ($tiny.PerRow -eq 1 -and -not $v.HorizontalScroll.Visible)
$f.Size = '1100,720'; Pump 100

# inserting
$v.Document = $MD::Parse("hello`n")
$v.InsertBoard()
Check "Insert board adds To do / Doing / Done after the caret line" ($v.Document.Blocks.Count -eq 3 -and $v.Document.Blocks[1].Kind.ToString() -eq 'Kanban' -and $v.Board(1).Cols.Count -eq 3 -and $v.Board(1).Cols[1].Name -eq 'Doing')
$nd = New-Object ($asm.GetType('Konbini.Notes.NoteDoc')); $nd.Blocks.Clear(); $nd.Blocks.Add($asm.GetType('Konbini.Notes.Block').GetMethod('NewBoard').Invoke($null, @($null)))
Check "a new board note is one fence with three columns" ($MD::Write($nd) -eq "``````konbini-kanban`n## To do`n## Doing`n## Done`n```````n")
$f.Close()
# the card dialog
$card = $MD::Parse($kbMd).Blocks[1].GetBoard().Cols[0].Cards[0]
$dlg = [Activator]::CreateInstance($KD, @($card, 'To do')); $dlg.Show(); Pump 200
$dtitle = $KD.GetField('title', $NI).GetValue($dlg); $ddue = $KD.GetField('due', $NI).GetValue($dlg); $dcommit = $KD.GetMethod('Commit', $NI)
$ddue.Text = '2026-02-30'
$badOk = $dcommit.Invoke($dlg, @($card))
$ddue.Text = ''; $dtitle.Text = 'Renamed'
$goodOk = $dcommit.Invoke($dlg, @($card))
Check "dialog refuses a bad date and saves a cleared one" ((-not $badOk) -and $goodOk -and $dlg.Result.Title -eq 'Renamed' -and $dlg.Result.Due -eq '' -and $dlg.Result.Items.Count -eq 2 -and $card.Title -eq 'Write the release notes')
$dlg.Close()
$KM.GetField('TodayOverride').SetValue($null, $null)

# ---------- vault ----------
$root = Join-Path $env:TEMP ("konbini-notes-test-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $root | Out-Null
try {
  $vault = $asm.GetType('Konbini.Notes.Vault').GetConstructor([type[]]@([string])).Invoke([object[]]@([string]$root))
  $a = $vault.Create('', 'Alpha'); $vault.Write($a, "# Alpha`n`nSee [[Beta]].`n")
  $b2 = $vault.Create('', 'Beta'); $vault.Write($b2, "Beta body with needle`n")
  Check "create never overwrites" ($vault.Create('', 'Alpha') -eq 'Alpha 2.md')
  Check "write is atomic and readable" ($vault.Read($a) -eq "# Alpha`n`nSee [[Beta]].`n" -and -not (Get-ChildItem $root -Filter '*.konbini-tmp'))
  Check "wiki link resolves" ($vault.Resolve('Beta') -eq 'Beta.md')
  Check "backlinks" (@($vault.Backlinks('Beta.md')) -contains 'Alpha.md')
  Check "search finds text" ((@($vault.Search('needle', 10)) | ForEach-Object { $_.Note }) -contains 'Beta.md')
  $threw = $false; try { $vault.Full('..\outside.md') } catch { $threw = $true }
  Check "paths outside the vault are refused" $threw
  $dir = $vault.CreateFolder('', 'Folder'); $moved = $vault.Move('Beta.md', $dir)
  Check "move into a folder" ($moved -eq 'Folder\Beta.md' -and (Test-Path "$root\Folder\Beta.md"))
  Check "rename (case only)" ($vault.Rename('Alpha.md', 'alpha') -eq 'alpha.md')
  $t = $vault.Trash('alpha.md')
  Check "trash moves, doesn't delete" ((Test-Path $t) -and -not (Test-Path "$root\alpha.md"))
  Check "trash is hidden from notes" (-not (@($vault.Notes()) | Where-Object { $_ -like '.konbini*' }))
  Set-ItemProperty "$root\Folder\Beta.md" -Name IsReadOnly -Value $true
  $threw = $false; try { $vault.Write('Folder\Beta.md', 'x') } catch { $threw = $true }
  Check "read-only notes aren't written" ($threw -and (Get-Content "$root\Folder\Beta.md" -Raw) -match 'needle')
  Set-ItemProperty "$root\Folder\Beta.md" -Name IsReadOnly -Value $false
  # drawings write their picture into assets\ and link it after the fence
  $DA::Sync($drawDoc, 'My note.md', $vault)
  $drawId = $drawDoc.Blocks[1].GetModel().Id
  $svgRel = "assets\My note-drawing-$drawId.svg"
  Check "SVG written into assets" ((Test-Path "$root\$svgRel") -and (Get-Content "$root\$svgRel" -Raw) -match '<svg' -and (Get-Content "$root\$svgRel" -Raw) -match '<ellipse' -and (Get-Content "$root\$svgRel" -Raw) -match '<polygon')
  $withPic = $MD::Write($drawDoc)
  Check "picture line follows the fence" ($withPic -match ('(?s)```\n!\[\]\(assets/My%20note-drawing-' + $drawId + '\.svg\)\n'))
  $reread = $MD::Parse($withPic)
  Check "note with a picture line round-trips" ($MD::Write($reread) -eq $withPic -and $reread.Blocks.Count -eq $drawDoc.Blocks.Count)
  $vault.Write('My note.md', $withPic)
  Check "note saved to the vault with its drawing" ((Get-Content "$root\My note.md" -Raw) -match 'konbini-drawing' -and -not (Get-ChildItem $root -Recurse -Filter '*.konbini-tmp'))
  $threw = $false; try { $vault.Full('assets\..\..\x.svg') } catch { $threw = $true }
  Check "asset paths outside the vault are refused" $threw
  # ---------- building blocks and HTML export ----------
  $BD = $asm.GetType('Konbini.Notes.BlockData'); $BT = $asm.GetType('Konbini.Notes.BlockTypes'); $BH = $asm.GetType('Konbini.Notes.BlockHtml')
  $HE = $asm.GetType('Konbini.Notes.HtmlExport'); $BL = $asm.GetType('Konbini.Notes.BlockLibrary'); $BLK = $asm.GetType('Konbini.Notes.Block')
  $acc = [Drawing.Color]::FromArgb(37, 99, 235)
  function NB($id) { $BD.GetMethod('New').Invoke($null, @($BT::Find($id))) }
  Check "15 block types registered" (@($BT::All).Count -eq 15)
  $d = (NB 'callout'); $d.P['title'] = 'T1'; $d.P['text'] = 'Hello <script>alert(1)</script> & "more"'
  $html = $BH::Generate($d, $acc)
  Check "user text is HTML-escaped" ($html -notmatch '<script' -and $html -match '&lt;script&gt;' -and $html -match '&amp;')
  $blk = $BLK::NewHtml($d, $html)
  Check "block JSON can't close the comment" ($blk.Data -notmatch '<|>|-->')
  $doc = $MD::Parse("Intro`n"); $doc.Blocks.Add($blk)
  $mdt = $MD::Write($doc)
  Check "block is written as comment + html + closing comment" ($mdt -match '(?s)<!-- konbini-block \{.*\} -->\n<div.*\n<!-- /konbini-block -->\n$')
  $re = $MD::Parse($mdt)
  Check "html block parses as one atom block" ($re.Blocks.Count -eq 2 -and $re.Blocks[1].Kind.ToString() -eq 'Html' -and $re.Blocks[1].GetHtml().Str('title') -eq 'T1')
  Check "unedited block round-trips byte for byte" ($MD::Write($re) -eq $mdt)
  $hand = $mdt.Replace('</div>', '</div><!--x-->')
  Check "hand-edited html in an untouched block is kept" ($MD::Write($MD::Parse($hand)) -eq $hand)
  $d2 = $re.Blocks[1].GetHtml(); $d2.P['title'] = 'Changed title'; $re.Blocks[1].SetHtml($d2, $BH::Generate($d2, $acc))
  $mdt2 = $MD::Write($re)
  Check "edited block regenerates its html and json" ($mdt2 -match 'Changed title' -and $mdt2 -notmatch 'T1' -and $MD::Parse($mdt2).Blocks[1].GetHtml().Str('title') -eq 'Changed title')
  $bad1 = "<!-- konbini-block {not json} -->`n<div>x</div>`n<!-- /konbini-block -->`n"
  $bad2 = "<!-- konbini-block {`"type`":`"zzz`",`"props`":{}} -->`n<div>x</div>`n<!-- /konbini-block -->`n"
  Check "corrupt or unknown blocks stay raw and keep their text" ($MD::Parse($bad1).Blocks[0].Kind.ToString() -eq 'Raw' -and $MD::Write($MD::Parse($bad1)) -eq $bad1 -and $MD::Parse($bad2).Blocks[0].Kind.ToString() -eq 'Raw' -and $MD::Write($MD::Parse($bad2)) -eq $bad2)
  $btn = (NB 'button'); $btn.P['link'] = 'javascript:alert(1)'
  Check "unsafe href is dropped" ($BH::Generate($btn, $acc) -notmatch 'javascript')
  $btn.P['link'] = 'https://example.com/a'
  Check "https href is kept" ($BH::Generate($btn, $acc) -match 'href="https://example\.com/a"')
  $im = (NB 'image'); $im.P['src'] = '..\..\secret.png'
  Check "image outside the vault is refused" ($BH::Generate($im, $acc) -notmatch 'secret')
  Check "every type builds html with no script or external resource" (-not (@($BT::All) | Where-Object { $h = $BH::Generate($BD.GetMethod('New').Invoke($null, @($_.psobject.BaseObject)), $acc); $h -match '<script|src="http|url\(http|<link ' }))

  # picture import copies into assets\ with a unique name
  $png = Join-Path $root 'pic.png'; $pb = New-Object Drawing.Bitmap 40, 30; $pg = [Drawing.Graphics]::FromImage($pb); $pg.Clear([Drawing.Color]::Tomato); $pg.Dispose(); $pb.Save($png, [Drawing.Imaging.ImageFormat]::Png); $pb.Dispose()
  $err = $null; $rel1 = $BL::ImportImage($vault, $png, [ref]$err); $rel2 = $BL::ImportImage($vault, $png, [ref]$err)
  Check "image is copied into assets" ($rel1 -eq 'assets/pic.png' -and (Test-Path "$root\assets\pic.png") -and (Test-Path $png))
  Check "second import gets a unique name" ($rel2 -eq 'assets/pic 2.png' -and (Test-Path "$root\assets\pic 2.png"))
  $txt = Join-Path $root 'x.txt'; 'hi' | Set-Content $txt; $err = $null
  Check "non-pictures are refused" ($null -eq $BL::ImportImage($vault, $txt, [ref]$err) -and $err)

  # my blocks
  $nm = $BL::Save($vault, 'My callout', $d); $nm2 = $BL::Save($vault, 'My callout', $d)
  $mine = $BL::List($vault)
  Check "my blocks save and load" ($nm -eq 'My callout' -and $nm2 -eq 'My callout 2' -and @($mine).Count -eq 2 -and $mine[0].Value.Str('title') -eq 'T1' -and (Test-Path "$root\.konbini\blocks\My callout.json"))
  $BL::Delete($vault, 'My callout 2')
  Check "my block can be deleted" (@($BL::List($vault)).Count -eq 1)

  # editor: insert, edit, move (one undo step each)
  $f = New-Object Windows.Forms.Form; $f.Size = '960,640'
  $v = [Activator]::CreateInstance($asm.GetType('Konbini.Notes.DocView')); $v.Dock = 'Fill'; $f.Controls.Add($v); $f.Show(); Pump 200
  $v.Document = $MD::Parse("A`n`nB`n`nC`n")
  Check "move a block down" ($v.MoveBlock(0, 2) -and $MD::Write($v.Document) -eq "B`n`nC`n`nA`n")
  $v.Undo(); Check "block move is one undo step" ($MD::Write($v.Document) -eq "A`n`nB`n`nC`n")
  $v.Redo(); $v.Undo()
  $v.Document = $MD::Parse("Top`n`n"); $v.InsertHtml((NB 'banner'))
  Check "InsertHtml adds a selectable block" ($v.SelectedHtmlIndex -ge 0 -and $MD::Write($v.Document) -match 'konbini-block' -and $v.SelectedHtmlData.Type -eq 'banner')
  $i = $v.SelectedHtmlIndex; $nd = $v.SelectedHtmlData; $nd.P['title'] = 'Edited'; $v.UpdateHtml($i, $nd, $null)
  Check "UpdateHtml changes the block" ($MD::Write($v.Document) -match 'Edited')
  $v.Undo(); Check "block edit is one undo step" ($MD::Write($v.Document) -notmatch 'Edited' -and $MD::Write($v.Document) -match 'Welcome')
  $v.MoveBlock($i, 0); $first = $v.Document.Blocks[0].Kind.ToString(); $v.Undo()
  Check "html block moves like any block" ($first -eq 'Html' -and $v.Document.Blocks[0].Kind.ToString() -ne 'Html')
  $v.DuplicateBlock($i); Check "duplicate block" (@($v.Document.Blocks | Where-Object { $_.Kind.ToString() -eq 'Html' }).Count -eq 2)
  $v.DeleteBlock($i); Check "delete block" (@($v.Document.Blocks | Where-Object { $_.Kind.ToString() -eq 'Html' }).Count -eq 1)
  $f.Close()

  # properties pane
  $pf = New-Object Windows.Forms.Form; $pf.Size = '400,700'
  $pane = [Activator]::CreateInstance($asm.GetType('Konbini.Notes.BlockPane')); $pf.Controls.Add($pane); $pf.Show(); Pump 200
  $global:paneEvents = 0
  $null = Register-ObjectEvent -InputObject $pane -EventName Changed -Action { $global:paneEvents++ } -SourceIdentifier paneChanged
  $pane.Sync((NB 'cardgrid')); Pump 200
  function Find-All($c, $type) { foreach ($k in $c.Controls) { if ($k -is $type) { $k }; Find-All $k $type } }
  $tbs = @(Find-All $pane ([Windows.Forms.TextBox]))
  Check "pane builds fields from the schema (text boxes, list items)" ($pane.Visible -and $tbs.Count -ge 6)
  ($tbs | Where-Object { $_.Text -eq 'First' } | Select-Object -First 1).Text = 'Typed in the pane'; Pump 100
  Check "editing a field raises Changed with the new data" ($global:paneEvents -ge 1 -and $pane.Data.Items('items')[0]['title'] -eq 'Typed in the pane')
  $pane.Sync($null); Check "pane hides when nothing is selected" (-not $pane.Visible)
  Unregister-Event paneChanged; $pf.Close()

  # export
  $kb = $MD::Parse("``````konbini-kanban`n## To do`n- [ ] Write <b>docs</b> #red`n`n## Done`n- [x] Ship`n```````n").Blocks[0]
  $ex = $MD::Parse("# Export me`n`nText with **bold**, ==hi== and [site](https://example.com) and [[Alpha 2]] and [[Missing]].`n`n- a`n  - nested`n- b`n`n``````js`nif (a < b && c) {}`n```````n")
  $ex.Blocks.Add($drawDoc.Blocks[1].Clone()); $ex.Blocks.Add($kb)
  $pic = (NB 'image'); $pic.P['src'] = 'assets/pic.png'; $pic.P['caption'] = 'A "pic"'
  $ex.Blocks.Add($BLK::NewHtml($pic, $BH::Generate($pic, $acc))); $ex.Blocks.Add($BLK::NewHtml($d, $BH::Generate($d, $acc)))
  $imgF = [Func[string, string]] { param($r) Join-Path $root ($r -replace '/', '\') }
  $linkF = [Func[string, string]] { param($n) if ($n -eq 'Alpha 2') { 'Alpha%202.html' } else { $null } }
  $page = $HE::Build($ex, 'Export me', $imgF, $linkF)
  $xml = New-Object Xml.XmlDocument; $xmlOk = $true; try { $xml.LoadXml($page) } catch { $xmlOk = $false; Write-Host $_ }
  Check "export is well-formed" $xmlOk
  Check "export has no external resources" ($page -notmatch 'src\s*=\s*"https?:' -and $page -notmatch 'url\(\s*[''"]?https?:' -and $page -notmatch '<link ' -and $page -notmatch '@import' -and $page -notmatch '<script')
  Check "export embeds the picture as a data URI" ($page -match 'src="data:image/png;base64,[A-Za-z0-9+/=]{20,}')
  Check "export inlines the drawing as svg" ($page -match '<figure class="drawing"><svg')
  Check "export draws the board as columns" ($page -match 'class="kanban"' -and $page -match 'To do' -and $page -notmatch '<b>docs')
  Check "export styles text, links and wiki links" ($page -match '<strong>bold</strong>' -and $page -match '<mark' -and $page -match 'href="https://example\.com/?"' -and $page -match 'href="Alpha%202\.html"' -and $page -notmatch 'href="Missing')
  Check "export nests lists and escapes code" ($page -match '<ul>\s*<li>a<ul>' -and $page -match 'a &lt; b &amp;&amp; c')
  Check "export has note style and print css" ($page -match '@media print' -and $page -match '<title>Export me</title>' -and $page -match 'max-width')
  Check "export escapes block text" ($page -notmatch '<script' -and $page -match '&lt;script&gt;')

  $vault.Dispose()

  # ---------- slim themed scrollbar ----------
  $ST = $asm.GetType('Konbini.SlimScrolling'); $ThemeT = $asm.GetType('Konbini.Theme')
  $tf = New-Object Windows.Forms.Form; $tf.Size = '500,400'; $tf.StartPosition = 'Manual'; $tf.Location = '60,60'
  $pnl = New-Object Windows.Forms.Panel; $pnl.Dock = 'Fill'; $pnl.AutoScroll = $true
  $tall = New-Object Windows.Forms.Panel; $tall.Size = '300,1200'; $pnl.Controls.Add($tall); $tf.Controls.Add($pnl); $tf.Show(); Pump 100
  $ThemeT.GetMethod('Apply', [type[]]@([Windows.Forms.Control])).Invoke($null, [object[]]@($tf.psobject.BaseObject)) | Out-Null
  $h0 = $pnl.Handle; $ST::Flush(); Pump 300
  Check "swapping in the slim bar keeps the target's window handle" ($pnl.Handle -eq $h0 -and $ST::LastError -eq $null)
  $bar = $ST::BarFor($pnl); $hostPnl = $ST::HostFor($pnl); $vsw = [Windows.Forms.SystemInformation]::VerticalScrollBarWidth
  Check "slim bar replaces the native one on a page panel" ($bar -ne $null -and $pnl.Parent -eq $hostPnl -and $bar.Visible -and $bar.CanScroll)
  Check "slim bar covers the native bar exactly (layout unchanged, nothing clipped)" ($bar.Width -eq $vsw -and ($bar.Left + $bar.Width) -eq $hostPnl.ClientSize.Width -and $bar.Height -eq $hostPnl.ClientSize.Height -and $hostPnl.Controls.GetChildIndex($bar) -eq 0 -and $pnl.ClientSize.Width -eq $pnl.Width - $vsw)
  Check "no horizontal scrollbar" (-not $pnl.HorizontalScroll.Visible)
  $bar.ScrollTo(300); Pump 100
  Check "setting the slim bar's value scrolls the panel" (-$pnl.AutoScrollPosition.Y -eq 300 -and $bar.Value -eq 300)
  $omd = $bar.GetType().GetMethod('OnMouseDown', $NI); $omm = $bar.GetType().GetMethod('OnMouseMove', $NI); $omu = $bar.GetType().GetMethod('OnMouseUp', $NI)
  $th = $bar.Thumb; $x0 = $th.X + 2; $y0 = $th.Y + 6
  function Fire2($m, $y) { $e = New-Object Windows.Forms.MouseEventArgs ([Windows.Forms.MouseButtons]::Left), 1, $x0, $y, 0; $m.Invoke($bar, [object[]]@($e.psobject.BaseObject)) | Out-Null }
  Fire2 $omd $y0; Fire2 $omm ($y0 + 40); Fire2 $omu ($y0 + 40); Pump 100
  Check "dragging the thumb scrolls the panel" (-$pnl.AutoScrollPosition.Y -gt 300)
  $before = -$pnl.AutoScrollPosition.Y; $th = $bar.Thumb; $x0 = $th.X + 2
  Fire2 $omd ($bar.Height - 3); Fire2 $omu ($bar.Height - 3); Pump 100
  Check "clicking the track pages down" (-$pnl.AutoScrollPosition.Y -gt $before)
  $tall.Height = 100; Pump 300
  Check "slim bar hides when nothing scrolls" (-not $bar.Visible)
  $tall.Height = 1200; Pump 300
  Check "slim bar returns when content overflows again" ($bar.Visible -and $bar.CanScroll)
  # GDI/USER objects must not climb when slim-bar pages are built and thrown away (the crash seen after many windows)
  Add-Type -Namespace K -Name Gui -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern uint GetGuiResources(System.IntPtr p, uint flags);'
  function GuiCount($flag) { [GC]::Collect(); [GC]::WaitForPendingFinalizers(); [K.Gui]::GetGuiResources([Diagnostics.Process]::GetCurrentProcess().Handle, $flag) }
  function Churn($n) { for ($k = 0; $k -lt $n; $k++) {
      $cf = New-Object Windows.Forms.Form; $cf.Size = '300,300'; $cf.StartPosition = 'Manual'; $cf.Location = '40,40'
      $cp = New-Object Windows.Forms.Panel; $cp.Dock = 'Fill'; $cp.AutoScroll = $true
      $ct = New-Object Windows.Forms.Panel; $ct.Size = '200,900'; $cp.Controls.Add($ct); $cf.Controls.Add($cp); $cf.Show(); Pump 20
      $ThemeT.GetMethod('Apply', [type[]]@([Windows.Forms.Control])).Invoke($null, [object[]]@($cf.psobject.BaseObject)) | Out-Null
      $ST::Flush(); Pump 20; $cf.Close(); $cf.Dispose() } }
  Churn 3; $g0 = GuiCount 0; $u0 = GuiCount 1
  Churn 25; $g1 = GuiCount 0; $u1 = GuiCount 1
  Check "GDI objects stay flat over 25 slim-bar pages ($g0 -> $g1)" ($g1 - $g0 -lt 40)
  Check "USER objects stay flat over 25 slim-bar pages ($u0 -> $u1)" ($u1 - $u0 -lt 40)
  $mn = $ThemeT.GetMethod('Menu').Invoke($null, @($false)); $mn.Items.Add('x') | Out-Null; $mn.Show(100, 100); Pump 50; $mn.Close(); Pump 300
  Check "a closed menu is disposed" ($mn.IsDisposed)
  $tb = New-Object Windows.Forms.TextBox; $tb.Multiline = $true; $tb.ScrollBars = 'Vertical'; $tb.Dock = 'Fill'; $tb.Text = (1..200 | ForEach-Object { "line $_" }) -join "`r`n"
  $tf.Controls.Clear(); $tf.Controls.Add($tb); $ThemeT.GetMethod('Apply', [type[]]@([Windows.Forms.Control])).Invoke($null, [object[]]@($tf.psobject.BaseObject)) | Out-Null; $ST::Flush(); Pump 300
  $tbar = $ST::BarFor($tb); $tbar.ScrollTo(50); Pump 100
  Check "slim bar scrolls a multi-line text box" ($tbar -ne $null -and $tbar.Visible -and $tb.GetFirstCharIndexFromLine(50) -ge 0 -and $tbar.Value -eq 50)
  $tf.Close(); Pump 100

  # ---------- workspace on/off in the shell ----------
  $fp = $SettingsT.GetField('FilePath').GetValue($null); $bak = "$fp.notestest"; if (Test-Path $fp) { Copy-Item $fp $bak -Force }
  try {
    $SettingsT.GetField('NotesVault').SetValue($null, $root); $SettingsT.GetField('LastWorkspace').SetValue($null, 'tools')
    $SettingsT.GetMethod('SetEnabled', [type[]]@([string], [bool])).Invoke($null, @('Notes workspace', $true))
    $form = [Activator]::CreateInstance($asm.GetType('Konbini.MainForm')); $form.Show(); Pump 500
    $sw = $form.GetType().GetField('wsSwitch', $NI).GetValue($form)
    Check "switch shown when Notes is on" $sw.Visible
    $form.GetType().GetMethod('SwitchWorkspace', $NI).Invoke($form, @($true)) | Out-Null; Pump 300
    $ws = $form.GetType().GetField('notes', $NI).GetValue($form)
    Check "Notes page shown" ($ws -ne $null -and $ws.View.Parent -ne $null)
    $ws.Open('Alpha 2.md'); Pump 100
    Check "tree selection follows the open note" ($ws.SelectedRel -eq 'Alpha 2.md' -and $ws.CurrentRel -eq 'Alpha 2.md')
    $PromptT = $asm.GetType('Konbini.Notes.Prompt')
    $PromptT.GetField('AutoAnswer').SetValue($null, [Func[string, string]]{ param($v0) 'Plan board' })
    $ws.GetType().GetMethod('NewBoard', $NI).Invoke($ws, @('')) | Out-Null; Pump 200
    Check "after New board the tree selects the new, renamed board" ($ws.CurrentRel -eq 'Plan board.md' -and $ws.SelectedRel -eq $ws.CurrentRel)
    $wtree = $ws.GetType().GetField('tree', $NI).GetValue($ws)
    $PromptT.GetField('AutoAnswer').SetValue($null, [Func[string, string]]{ param($v0) 'Roadmap' })
    $ws.GetType().GetMethod('RenameNode', $NI).Invoke($ws, @($wtree.SelectedNode)) | Out-Null; Pump 200
    Check "after rename the tree still selects the open note" ($ws.CurrentRel -eq 'Roadmap.md' -and $ws.SelectedRel -eq 'Roadmap.md' -and $wtree.SelectedNode.Text -eq 'Roadmap')
    $ws.Open('Alpha 2.md'); Pump 100
    Check "reopening another note moves the selection" ($ws.SelectedRel -eq 'Alpha 2.md')
    $sl = $ws.GetType().GetField('savedLbl', $NI).GetValue($ws)
    Check "savedLbl shows no vault or folder path after Open" ($sl.Text -notlike "*$root*" -and $sl.Text -notmatch '\\')
    $nbox = $form.GetType().GetField('nav', $NI).GetValue($form); $tsd = $form.GetType().GetField('toolSide', $NI).GetValue($form)
    $swm = $form.GetType().GetMethod('SwitchWorkspace', $NI); $okSw = $true
    for ($i = 0; $i -lt 10; $i++) {
      $swm.Invoke($form, @($false)) | Out-Null; Pump 30
      if (-not ($nbox.Visible -and -not $ws.Sidebar.Visible)) { $okSw = $false }
      $swm.Invoke($form, @($true)) | Out-Null; Pump 30
      if (-not ($ws.Sidebar.Visible -and -not $nbox.Visible -and $ws.View.Parent -ne $null)) { $okSw = $false }
    }
    Check "switching Tools/Notes 10 times leaves the right controls visible" $okSw
    $PromptT.GetField('AutoAnswer').SetValue($null, $null)
    Check "tree is owner-drawn with no native selection" ($wtree.DrawMode -eq 'OwnerDrawAll' -and -not $wtree.ShowPlusMinus)
    $ed = $ws.GetType().GetField('editor', $NI).GetValue($ws); $ed.InsertText('Hello'); $ws.Flush()
    Check "autosave writes the note" ((Get-Content "$root\Alpha 2.md" -Raw) -eq "Hello`n")
    $ed.ToggleBold(); $ed.ToggleItalic()
    Check "toolbar B and I show active with no selection" ($ws.FormatActive('bold') -and $ws.FormatActive('italic') -and -not $ws.FormatActive('strike'))
    $ed.ToggleBold()
    Check "toolbar B goes inactive when toggled off" (-not $ws.FormatActive('bold') -and $ws.FormatActive('italic'))
    # colour grid: squares without hex text; picking applies the colour; the applied colour is ticked
    $ed.SelectAll()
    $cg = $ws.BuildColourGrid($false)
    $hexy = @(@($cg.Labels) + @($cg.CellNames) | Where-Object { $_ -match '#?[0-9a-fA-F]{6}\b' -or $_ -match '^#' })
    Check "text colour grid: Default + about 16 colours, no hex labels" ($cg.CellNames[0] -eq 'Default' -and $cg.SquareCount -ge 17 -and $hexy.Count -eq 0)
    $null = $cg.ActivateNamed('Red')
    Check "picking Red in the grid colours the selection" ($ed.CurrentStyle.Fore.R -eq 220 -and $ed.CurrentStyle.Fore.G -eq 38)
    $cg2 = $ws.BuildColourGrid($false)
    Check "the colour already applied carries the tick" ($cg2.IsTicked(1) -and -not $cg2.IsTicked(2))
    $null = $cg2.ActivateNamed('Default')
    Check "the Default square clears the colour" ($ed.CurrentStyle.Fore -eq $null)
    $hg = $ws.BuildColourGrid($true)
    Check "highlight grid: None + about 10 soft colours" ($hg.CellNames[0] -eq 'None' -and $hg.SquareCount -ge 11 -and $hg.SquareCount -le 13)
    $null = $hg.ActivateNamed('Yellow')
    Check "picking Yellow highlights the selection" ($ed.CurrentStyle.Back.R -eq 255 -and $ed.CurrentStyle.Back.G -eq 235)
    $null = $hg.ActivateNamed('None')
    Check "the None square removes the highlight" ($ed.CurrentStyle.Back -eq $null)
    $cg.Dispose(); $cg2.Dispose(); $hg.Dispose()
    # the popup: opens as one window, Esc closes and disposes it, focus goes back to the editor
    $forms0 = [Windows.Forms.Application]::OpenForms.Count
    $ws.GetType().GetMethod('ShowColourGrid', $NI).Invoke($ws, @($false, $ws.GetType().GetField('colourBtn0', $NI).GetValue($ws))) | Out-Null; Pump 200
    $pop = @([Windows.Forms.Application]::OpenForms | Where-Object { $_.GetType().Name -eq 'PopupForm' })
    Check "the colour button opens the grid popup" ($pop.Count -eq 1)
    if ($pop.Count -eq 1) {
      $pg = $pop[0].Controls[0]
      Check "the popup hosts a ColourGrid" ($pg.GetType().Name -eq 'ColourGrid')
      $null = $pg.HandleKey('Down'); $null = $pg.HandleKey('Escape'); Pump 300
      Check "Esc closes and disposes the popup" ($pop[0].IsDisposed -and [Windows.Forms.Application]::OpenForms.Count -eq $forms0)
    }
    $ed.SelectAll(); $ed.SetForeColor($null); $ed.SetHighlight($null)
    # inspector: Insert gallery and Properties, inside the page (no separate window)
    $insp = $ws.Inspector
    $formsBefore = [Windows.Forms.Application]::OpenForms.Count
    Check "the inspector starts closed" (-not $insp.Visible)
    $ed.SelectBlock(0) | Out-Null
    $ws.OpenInsert(); Pump 500
    Check "Blocks opens the inspector on Insert" ($insp.Visible -and $insp.Mode -eq 'Insert' -and $insp.Gallery.Visible -and $insp.Gallery.TileCount -ge 15)
    Check "opening the gallery opens no window" ([Windows.Forms.Application]::OpenForms.Count -eq $formsBefore)
    $gflow = $insp.Gallery.GetType().GetField('flow', $NI).GetValue($insp.Gallery)
    Check "the gallery never scrolls sideways" (-not $gflow.HorizontalScroll.Visible)
    Check "the inspector is docked at the right at its default width" ($insp.Dock -eq 'Right' -and $insp.Width -ge 240 -and $insp.Width -le 480 -and -not $ws.InspectorOverlays)
    $nBlocks = $ed.Document.Blocks.Count
    $insp.Gallery.ChooseTile(0); Pump 300
    Check "clicking a preview inserts the block, selects it and switches to Properties" ($ed.Document.Blocks.Count -gt $nBlocks -and $ed.SelectedHtmlIndex -ge 0 -and $insp.Mode -eq 'Properties' -and $insp.Pane.Visible -and -not $insp.Gallery.Visible)
    $bi = $ed.SelectedHtmlIndex
    $ed.SelectBlock($bi + 1) | Out-Null; Pump 200
    Check "deselecting after opening Insert returns to Insert" ($insp.Visible -and $insp.Mode -eq 'Insert')
    $ed.SelectBlock($bi) | Out-Null; Pump 200
    Check "selecting a block opens Properties" ($insp.Visible -and $insp.Mode -eq 'Properties' -and $insp.Pane.Visible)
    $escK = New-Object Windows.Forms.KeyEventArgs ([Windows.Forms.Keys]::Escape)
    $ed.GetType().GetMethod('OnKeyDown', $NI).Invoke($ed, [object[]]@($escK.psobject.BaseObject)) | Out-Null; Pump 200
    Check "Esc closes the inspector when nothing is selected in the editor" (-not $insp.Visible)
    $ed.SelectBlock($bi + 1) | Out-Null; Pump 100
    $ed.SelectBlock($bi) | Out-Null; Pump 200
    Check "a block selected without opening Insert opens Properties" ($insp.Visible -and $insp.Mode -eq 'Properties')
    $ed.SelectBlock($bi + 1) | Out-Null; Pump 200
    Check "deselecting then closes the inspector" (-not $insp.Visible)
    $ws.OpenInsert(); Pump 300
    $ClosePt = $insp.GetType().GetField('close', $NI).GetValue($insp)
    $ClosePt.GetType().GetMethod('OnClick', $NI).Invoke($ClosePt, [object[]]@([EventArgs]::Empty)) | Out-Null; Pump 100
    Check "the close button closes the inspector" (-not $insp.Visible)
    $ws.OpenInsert(); Pump 300
    $wide = $form.Width
    $form.Width = 560; Pump 500
    Check "on a narrow page the inspector overlays the editor instead of squeezing it" ($ws.InspectorOverlays -and $insp.Dock -eq 'None' -and $ed.Width -gt ($ed.Parent.ClientSize.Width - 20))
    $form.Width = $wide; Pump 500
    Check "back on a wide page the inspector docks again" (-not $ws.InspectorOverlays -and $insp.Dock -eq 'Right')
    $insp.Visible = $false; Pump 100
    for ($k = $ed.Document.Blocks.Count - 1; $k -ge 0; $k--) { if ($ed.Document.Blocks[$k].Kind.ToString() -eq 'Html') { $ed.DeleteBlock($k) } }
    $ed.SelectAll(); Pump 100
    $dash = [string][char]0x2014; $mid = [string][char]0xB7
    Pump 500
    Check "word count shows words and characters" ($ws.WordCountText -eq "1 word $mid 5 characters")
    Check "window title shows the note name" ($form.Text -eq "Alpha 2 $dash Konbini")
    $ws.GetType().GetMethod('SetVault', $NI).Invoke($ws, @([string]$root)) | Out-Null; Pump 200
    Check "last open note is restored after re-setting the vault" ($ws.CurrentRel -eq 'Alpha 2.md' -and (Test-Path "$root\.konbini\state.txt"))
    $QS = $asm.GetType('Konbini.Notes.QuickSwitcher')
    $fl = $QS.GetMethod('Filter').Invoke($null, @([string[]]@('Alpha.md', 'Beta plan.md', 'sub\Gamma.md'), 'bp'))
    Check "quick switcher fuzzy-matches" (@($fl).Count -eq 1 -and $fl[0] -eq 'Beta plan.md')
    $fl = $QS.GetMethod('Filter').Invoke($null, @([string[]]@('Alpha.md', 'Beta plan.md', 'sub\Gamma.md'), 'amm'))
    Check "quick switcher substring-matches in subfolders" (@($fl).Count -eq 1 -and $fl[0] -eq 'sub\Gamma.md')
    $form.GetType().GetMethod('SwitchWorkspace', $NI).Invoke($form, @($false)) | Out-Null; Pump 200
    Check "title returns to Tool Library in Tools" ($form.Text -eq "Konbini $dash Tool Library")
    $form.GetType().GetMethod('SwitchWorkspace', $NI).Invoke($form, @($true)) | Out-Null; Pump 200
    $SettingsT.GetMethod('SetEnabled', [type[]]@([string], [bool])).Invoke($null, @('Notes workspace', $false)); $SettingsT.GetMethod('Save').Invoke($null, $null); Pump 300
    Check "turning Notes off frees it and returns to Tools" (-not $sw.Visible -and $form.GetType().GetField('notes', $NI).GetValue($form) -eq $null -and -not $form.GetType().GetField('inNotes', $NI).GetValue($form))
    $form.Close(); Pump 200
  } finally { if (Test-Path $bak) { Move-Item $bak $fp -Force } }
} finally { Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue }

# ---------- screenshots (dark and light) ----------
if ($shots -ne '') {
  New-Item -ItemType Directory -Force $shots | Out-Null
  $fp2 = $SettingsT.GetField('FilePath').GetValue($null); $bak2 = "$fp2.notestest2"; if (Test-Path $fp2) { Copy-Item $fp2 $bak2 -Force }
  $oldMode = $SettingsT.GetField('ThemeMode').GetValue($null)
  try {
    foreach ($mode in 'Dark', 'Light') {
      $SettingsT.GetField('ThemeMode').SetValue($null, $mode); $asm.GetType('Konbini.Theme').GetMethod('Refresh').Invoke($null, $null)
      $f = New-Object Windows.Forms.Form; $f.Size = '960,640'; $f.StartPosition = 'Manual'; $f.Location = '40,40'
      $v = [Activator]::CreateInstance($asm.GetType('Konbini.Notes.DocView')); $v.Dock = 'Fill'; $f.Controls.Add($v)
      $asm.GetType('Konbini.Theme').GetMethod("Apply").Invoke($null, [object[]]@($f.psobject.BaseObject))
      $f.Show(); Pump 300
      $v.Document = $MD::Parse("# Sketch`n`nA drawing inside a note, with a toolbar while it's open.`n`n" + $drawMd.Substring($drawMd.IndexOf('```')).Split("`n")[0] + "`n")
      $v.Document = $drawDoc
      $v.ActivateDrawing(1, [Enum]::Parse($DT, 'Select')); $v.ActiveDrawing.Selected = $v.ActiveDrawing.M.Items[1].Id
      $f.Activate(); Pump 400
      $bmp = New-Object Drawing.Bitmap $f.Width, $f.Height
      $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($f.Location, [Drawing.Point]::Empty, $f.Size); $g.Dispose()
      $bmp.Save((Join-Path $shots "notes-drawing-$($mode.ToLower()).png"), [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
      # kanban board: full width, then a narrow window (columns wrap), then the card dialog
      $KM.GetField('TodayOverride').SetValue($null, [Nullable[datetime]][datetime]'2026-12-10')
      $v.Document = $MD::Parse("``````konbini-kanban`n$kbBody`n```````n")
      $f.Size = '1200,680'; Pump 400; $f.Activate(); Pump 300
      $bmp = New-Object Drawing.Bitmap $f.Width, $f.Height
      $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($f.Location, [Drawing.Point]::Empty, $f.Size); $g.Dispose()
      $bmp.Save((Join-Path $shots "notes-kanban-$($mode.ToLower()).png"), [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
      $f.Size = '620,760'; Pump 400; $f.Activate(); Pump 300
      $bmp = New-Object Drawing.Bitmap $f.Width, $f.Height
      $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($f.Location, [Drawing.Point]::Empty, $f.Size); $g.Dispose()
      $bmp.Save((Join-Path $shots "notes-kanban-narrow-$($mode.ToLower()).png"), [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
      $kcard = $MD::Parse("``````konbini-kanban`n$kbBody`n```````n").Blocks[0].GetBoard().Cols[0].Cards[0]
      $dlg = [Activator]::CreateInstance($KD, @($kcard, 'To do')); $dlg.StartPosition = 'Manual'; $dlg.Location = '120,60'; $dlg.Show(); Pump 400; $dlg.Activate(); Pump 300
      $bmp = New-Object Drawing.Bitmap $dlg.Width, $dlg.Height
      $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($dlg.Location, [Drawing.Point]::Empty, $dlg.Size); $g.Dispose()
      $bmp.Save((Join-Path $shots "notes-kanban-dialog-$($mode.ToLower()).png"), [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
      $dlg.Close()
      $KM.GetField('TodayOverride').SetValue($null, $null)
      # building blocks: every type, then a narrow window with the properties pane
      $f.Size = '1100,860'; $f.Location = '40,20'
      $acc2 = $asm.GetType('Konbini.Theme').GetField('Accent').GetValue($null)
      $picFile = Join-Path $env:TEMP 'konbini-shot-pic.png'; $pb = New-Object Drawing.Bitmap 600, 340
      $pg = [Drawing.Graphics]::FromImage($pb); $br = New-Object Drawing.Drawing2D.LinearGradientBrush ([Drawing.Point]::Empty), (New-Object Drawing.Point 600, 340), ([Drawing.Color]::Orange), ([Drawing.Color]::MediumPurple); $pg.FillRectangle($br, 0, 0, 600, 340); $pg.Dispose(); $pb.Save($picFile, [Drawing.Imaging.ImageFormat]::Png); $pb.Dispose()
      $v.ImagePath = [Func[string, string]] { param($r) $picFile }
      $groups = @(@('banner', 'callout', 'cardgrid', 'button'), @('columns', 'timeline', 'table', 'badges'), @('pricing', 'features', 'quote'), @('image', 'progress', 'divider', 'card'))
      $bn = 0
      foreach ($grp in $groups) {
        $bn++
        $bdoc = $MD::Parse("# Blocks $bn`n`nBuilding blocks sit between your text.`n")
        foreach ($id in $grp) { $bdat = NB $id; if ($id -eq 'image') { $bdat.P['src'] = 'assets/pic.png' }; $bdoc.Blocks.Add($BLK::NewHtml($bdat, $BH::Generate($bdat, $acc2))) }
        $v.Document = $bdoc; Pump 500; $f.Activate(); Pump 300
        $bmp = New-Object Drawing.Bitmap $f.Width, $f.Height
        $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($f.Location, [Drawing.Point]::Empty, $f.Size); $g.Dispose()
        $bmp.Save((Join-Path $shots "notes-blocks-$bn-$($mode.ToLower()).png"), [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
      }
      $bdoc = $MD::Parse("# Narrow`n`nA block with its properties.`n"); $bdat = NB 'cardgrid'; $bdoc.Blocks.Add($BLK::NewHtml($bdat, $BH::Generate($bdat, $acc2)))
      $shotPane = [Activator]::CreateInstance($asm.GetType('Konbini.Notes.BlockPane')); $f.Controls.Add($shotPane)
      $f.Size = '860,760'; $v.Document = $bdoc; $v.SelectBlock(2) | Out-Null; $shotPane.Sync($v.SelectedHtmlData)
      $asm.GetType('Konbini.Theme').GetMethod("Apply").Invoke($null, [object[]]@($shotPane)); Pump 500; $f.Activate(); Pump 300
      $bmp = New-Object Drawing.Bitmap $f.Width, $f.Height
      $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($f.Location, [Drawing.Point]::Empty, $f.Size); $g.Dispose()
      $bmp.Save((Join-Path $shots "notes-blocks-pane-$($mode.ToLower()).png"), [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
      $f.Size = '600,760'; Pump 500; $f.Activate(); Pump 300
      $bmp = New-Object Drawing.Bitmap $f.Width, $f.Height
      $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($f.Location, [Drawing.Point]::Empty, $f.Size); $g.Dispose()
      $bmp.Save((Join-Path $shots "notes-blocks-narrow-$($mode.ToLower()).png"), [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
      $f.Close(); Pump 100
    }
  } finally { $SettingsT.GetField('ThemeMode').SetValue($null, $oldMode); $asm.GetType('Konbini.Theme').GetMethod('Refresh').Invoke($null, $null); if (Test-Path $bak2) { Move-Item $bak2 $fp2 -Force } }
}


# ---------- screenshots: slim scrollbars and the tree (dark and light) ----------
if ($shots -ne '') {
  function Shot($form, $name) {
    $asm.GetType("Konbini.SlimScrolling").GetMethod("Flush", [type[]]@()).Invoke($null, $null); Pump 200; $form.Activate(); Pump 300
    $bmp = New-Object Drawing.Bitmap $form.Width, $form.Height
    $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($form.Location, [Drawing.Point]::Empty, $form.Size); $g.Dispose()
    $bmp.Save((Join-Path $shots $name), [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
  }
  $fp3 = $SettingsT.GetField('FilePath').GetValue($null); $bak3 = "$fp3.notestest3"; if (Test-Path $fp3) { Copy-Item $fp3 $bak3 -Force }
  $oldMode3 = $SettingsT.GetField('ThemeMode').GetValue($null)
  $root3 = Join-Path $env:TEMP ("konbini-notes-shots-" + [guid]::NewGuid().ToString('N').Substring(0, 8)); New-Item -ItemType Directory $root3 | Out-Null
  try {
    $long = "# A long note`n`n" + ((1..70 | ForEach-Object { "Paragraph $_ of a long note, long enough to wrap a little when the editor is narrow, so the page needs its scrollbar." }) -join "`n`n") + "`n"
    [IO.File]::WriteAllText("$root3\Long note.md", $long, $utf8)
    [IO.File]::WriteAllText("$root3\Board.md", "``````konbini-kanban`n## To do`n- [ ] Write it #blue`n## Doing`n- [ ] Ship it`n## Done`n- [x] Plan it`n```````n", $utf8)
    New-Item -ItemType Directory "$root3\Projects" | Out-Null
    foreach ($n in 'Alpha', 'Beta', 'Gamma') { [IO.File]::WriteAllText("$root3\Projects\$n.md", "# $n`n", $utf8) }
    foreach ($mode in 'Dark', 'Light') {
      $SettingsT.GetField('ThemeMode').SetValue($null, $mode); $asm.GetType('Konbini.Theme').GetMethod('Refresh').Invoke($null, $null)
      $SettingsT.GetField('NotesVault').SetValue($null, $root3); $SettingsT.GetField('LastWorkspace').SetValue($null, 'tools')
      $SettingsT.GetMethod('SetEnabled', [type[]]@([string], [bool])).Invoke($null, @('Notes workspace', $true))
      $form = [Activator]::CreateInstance($asm.GetType('Konbini.MainForm')); $form.StartPosition = 'Manual'; $form.Location = '30,30'; $form.Show(); $form.Size = '1100,640'; Pump 600
      $form.GetType().GetMethod('SwitchWorkspace', $NI).Invoke($form, @($true)) | Out-Null; Pump 400
      $ws = $form.GetType().GetField('notes', $NI).GetValue($form)
      $ws.Open('Long note.md'); Pump 600; Shot $form "notes-long-$($mode.ToLower()).png"
      $ws.Open('Board.md'); Pump 600; Shot $form "notes-tree-board-$($mode.ToLower()).png"
      $form.Size = '700,520'; Pump 500; Shot $form "notes-tree-board-small-$($mode.ToLower()).png"
      $form.GetType().GetMethod('SwitchWorkspace', $NI).Invoke($form, @($false)) | Out-Null; Pump 300
      $form.GetType().GetMethod('ShowSettings', $NI).Invoke($form, $null) | Out-Null; $form.Size = '1000,420'; Pump 700; Shot $form "tool-page-long-$($mode.ToLower()).png"
      $form.Size = '640,420'; Pump 500; Shot $form "tool-page-long-narrow-$($mode.ToLower()).png"
      $form.Close(); Pump 200
    }
  } finally {
    $SettingsT.GetField('ThemeMode').SetValue($null, $oldMode3); $asm.GetType('Konbini.Theme').GetMethod('Refresh').Invoke($null, $null)
    if (Test-Path $bak3) { Move-Item $bak3 $fp3 -Force }
    Remove-Item $root3 -Recurse -Force -ErrorAction SilentlyContinue
  }
}

if ($fail) { Write-Host "$fail failed" -ForegroundColor Red; exit 1 } else { Write-Host "All notes tests passed" }

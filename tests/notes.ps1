# Notes workspace: Markdown round-trip, editor typing and undo, vault file operations, search/backlinks,
# and turning the workspace on and off. Uses a temp vault; the real settings file is backed up and restored.
param([string]$shots = '')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe"))
function Pump($ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 } }
$fail = 0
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
  $vault.Dispose()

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
    $ed = $ws.GetType().GetField('editor', $NI).GetValue($ws); $ed.InsertText('Hello'); $ws.Flush()
    Check "autosave writes the note" ((Get-Content "$root\Alpha 2.md" -Raw) -eq "Hello`n")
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
      $f.Close(); Pump 100
    }
  } finally { $SettingsT.GetField('ThemeMode').SetValue($null, $oldMode); $asm.GetType('Konbini.Theme').GetMethod('Refresh').Invoke($null, $null); if (Test-Path $bak2) { Move-Item $bak2 $fp2 -Force } }
}

if ($fail) { Write-Host "$fail failed" -ForegroundColor Red; exit 1 } else { Write-Host "All notes tests passed" }

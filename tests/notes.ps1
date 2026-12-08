# Notes workspace: Markdown round-trip, editor typing and undo, vault file operations, search/backlinks,
# and turning the workspace on and off. Uses a temp vault; the real settings file is backed up and restored.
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

if ($fail) { Write-Host "$fail failed" -ForegroundColor Red; exit 1 } else { Write-Host "All notes tests passed" }

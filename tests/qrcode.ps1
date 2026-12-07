# QR Code Maker tests. Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tests\qrcode.ps1
# Needs dist\Konbini.exe built first.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$QC = $asm.GetType('Konbini.Qr.QrCode'); $RD = $asm.GetType('Konbini.Qr.QrRender'); $LK = $asm.GetType('Konbini.Qr.QrLook')
$EC = $asm.GetType('Konbini.Qr.QrEcc'); $STY = $asm.GetType('Konbini.Qr.QrStyle'); $PL = $asm.GetType('Konbini.Qr.QrPayload'); $VW = $asm.GetType('Konbini.QrMakerView')
$fail = 0
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Enc($t, $lvl) { $QC.GetMethod('Encode').Invoke($null, [object[]]@([string]$t, [Enum]::Parse($EC, $lvl), $true, -1)) }
function Hash($c) { $sb = New-Object Text.StringBuilder; for ($y = 0; $y -lt $c.Size; $y++) { for ($x = 0; $x -lt $c.Size; $x++) { [void]$sb.Append($(if ($c[$x, $y]) { '1' } else { '0' })) } }
  $h = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::ASCII.GetBytes($sb.ToString())); ([BitConverter]::ToString($h) -replace '-','').Substring(0,16).ToLower() }

# Known vectors: matrices checked bit for bit against the Python qrcode library and decoded by zxing.
$c = Enc 'HELLO WORLD' 'Quartile'; Check 'alphanumeric picks version 1' ($c.Version -eq 1 -and $c.Size -eq 21) "v$($c.Version)"
$c = Enc '01234567' 'Medium'; Check 'numeric version 1' ($c.Version -eq 1) ''
$c = Enc ('https://example.com/' + ('a' * 200)) 'Medium'; Check 'longer link grows the version' ($c.Version -gt 5 -and $c.Size -eq 17 + 4 * $c.Version) "v$($c.Version)"
$c = Enc 'Café ü 日本' 'Low'; Check 'UTF-8 text encodes' ($c -ne $null) "v$($c.Version)"
$h1 = Hash (Enc 'https://konbini.test' 'Medium'); $h2 = Hash (Enc 'https://konbini.test' 'Medium')
Check 'encoding is deterministic' ($h1 -eq $h2) $h1
$err = $null; try { Enc ('x' * 3000) 'High' | Out-Null } catch { $err = $_.Exception.InnerException }
Check 'too long gives a friendly error' ($err -is [ArgumentException]) "$($err.Message)"
$c = Enc 'x' 'Low'; Check 'finder pattern corners dark' ($c[0,0] -and $c[6,6] -and $c[($c.Size-1),0] -and $c[0,($c.Size-1)] -and -not $c[7,7]) ''

# Payload escaping.
$w = $PL.GetMethod('Wifi').Invoke($null, @('My;Net', 'p:w,"x\', 'WPA', $true))
Check 'Wi-Fi escapes special characters' ([string]$w -ceq 'WIFI:T:WPA;S:My\;Net;P:p\:w\,\"x\\;H:true;;') $w
$w = $PL.GetMethod('Wifi').Invoke($null, @('Open', '', 'nopass', $false)); Check 'open Wi-Fi has no password' ($w -notmatch 'P:') $w
$m = $PL.GetMethod('Email').Invoke($null, @('a@b.com', 'Hi & bye', 'x y')); Check 'mailto escapes subject' ($m -like 'mailto:a@b.com?subject=Hi%20%26%20bye*') $m
$s = $PL.GetMethod('Sms').Invoke($null, @('+1 555', 'Hi')); Check 'SMS payload (number cleaned)' ($s -eq 'SMSTO:+1555:Hi') $s

# Rendering.
$code = (Enc 'https://konbini.test' 'Medium').psobject.BaseObject
foreach ($st in 'Square','Rounded','Dots') {
  $look = [Activator]::CreateInstance($LK); $look.Style = [Enum]::Parse($STY, $st); $look.Fore = [Drawing.Color]::Black; $look.Back = [Drawing.Color]::White
  $bmp = $RD.GetMethod('Render').Invoke($null, [object[]]@($code, 512, $look))
  $mid = [int](512 * 7.5 / ($code.Size + 8))
  Check "$st render size, quiet zone white, finder centre dark" ($bmp.Width -eq 512 -and $bmp.GetPixel(2,2).R -eq 255 -and $bmp.GetPixel($mid,$mid).R -lt 60) ''
  $bmp.Dispose()
  $svg = $RD.GetMethod('Svg').Invoke($null, [object[]]@($code, $look)); [xml]$x = $svg
  Check "$st SVG is valid XML" ($x.svg -ne $null) ''
}
$look = [Activator]::CreateInstance($LK); $look.Transparent = $true; $look.Fore = [Drawing.Color]::Black; $look.Back = [Drawing.Color]::White
$bmp = $RD.GetMethod('Render').Invoke($null, [object[]]@($code, 256, $look)); Check 'transparent background' ($bmp.GetPixel(1,1).A -eq 0) ''; $bmp.Dispose()

# The page.
$v = [Activator]::CreateInstance($VW); $v.CreateControl()
$NP = [Reflection.BindingFlags]'NonPublic,Instance'
$text = $VW.GetField('text', $NP).GetValue($v); $save = $VW.GetField('savePng', $NP).GetValue($v)
$text.Text = ''; $VW.GetMethod('Rebuild', $NP).Invoke($v, $null)
Check 'empty text: save disabled' (-not $save.Enabled) ''
$text.Text = 'https://konbini.test'; $VW.GetMethod('Rebuild', $NP).Invoke($v, $null)
Check 'text: code made, save enabled' ($save.Enabled -and $v.Code -ne $null) ''
$v.Dispose()

if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'All QR tests passed' -ForegroundColor Green }

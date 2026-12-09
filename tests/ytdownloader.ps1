# YouTube Downloader tests. Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tests\ytdownloader.ps1 [-offline]
# Needs dist\Konbini.exe built first. Online, it installs yt-dlp (and ffmpeg) into the real deps folder if missing, then
# downloads "Me at the zoo" (19 s) at 240p and as MP3. -offline runs only the link parsing and error wording checks.
param([switch]$offline)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe"))
$Y = $asm.GetType('Konbini.Video.YtDlp'); $FF = $asm.GetType('Konbini.Video.Ffmpeg'); $DM = $asm.GetType('Konbini.Deps.DepManager')
$script:fail = 0
function Check($name, $ok, $detail = '') { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }
function Pump($ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 20 } }
function WaitFor($sb, $ms = 120000) { $sw = [Diagnostics.Stopwatch]::StartNew(); while (-not (& $sb)) { if ($sw.ElapsedMilliseconds -gt $ms) { return $false }; Pump 100 }; $true }
function Id($t) { $Y.GetMethod('VideoId').Invoke($null, @([string]$t)) }

# ---- links: only YouTube video IDs get through ----
$zoo = 'jNQXAC9IVRw'
Check 'watch link' ((Id "https://www.youtube.com/watch?v=$zoo&t=5s") -eq $zoo)
Check 'short link' ((Id "https://youtu.be/${zoo}?si=abc") -eq $zoo)
Check 'shorts link' ((Id "youtube.com/shorts/$zoo") -eq $zoo)
Check 'mobile link' ((Id "https://m.youtube.com/watch?v=$zoo") -eq $zoo)
Check 'bare id' ((Id "  $zoo ") -eq $zoo)
Check 'other site refused' ($null -eq (Id "https://evil.example.com/watch?v=$zoo"))
Check 'lookalike host refused' ($null -eq (Id "https://youtube.com.evil.example/watch?v=$zoo"))
Check 'option injection refused' ($null -eq (Id "--exec calc https://youtu.be/$zoo"))
Check 'playlist without video refused' ($null -eq (Id "https://www.youtube.com/playlist?list=PL123"))
Check 'junk refused' ($null -eq (Id "hello"))
$f = { param($e) $Y.GetMethod('Friendly').Invoke($null, @([string]$e)) }
Check 'error: offline' ((& $f "ERROR: [youtube] x: Unable to download API page: getaddrinfo failed") -like "Couldn't reach YouTube*")
Check 'error: rate limited' ((& $f "WARNING: HTTP Error 429: Too Many Requests`nERROR: [youtube] $($zoo): Sign in to confirm you're not a bot.") -like "YouTube is limiting*")
Check 'error: private' ((& $f "ERROR: [youtube] $($zoo): Private video. Sign in if you've been granted access") -like "*signed-in account*")

if ($offline) { if ($script:fail) { exit 1 } else { Write-Host "All offline checks passed."; exit 0 } }

$T = Join-Path $env:TEMP ("konbini-yt " + [guid]::NewGuid().ToString('N').Substring(0, 6) + " ü"); New-Item -ItemType Directory $T | Out-Null
try {
    # ---- components ----
    $ydep = $Y.GetProperty('Dep').GetValue($null); $fdep = $FF.GetProperty('Dep').GetValue($null)
    $DM.GetMethod('EnsureInstalled').Invoke($null, [object[]]@($ydep, $null, $null))
    if (-not $DM.GetMethod('IsInstalled').Invoke($null, @($fdep))) {
        if (Test-Path "$PSScriptRoot\..\models\ffmpeg.exe") { $DM.GetMethod('InstallFromFile').Invoke($null, @($fdep, [string](Resolve-Path "$PSScriptRoot\..\models\ffmpeg.exe"))) }
        else { $DM.GetMethod('EnsureInstalled').Invoke($null, [object[]]@($fdep, $null, $null)) }
    }
    Check 'yt-dlp installed and verified' ($DM.GetMethod('IsInstalled').Invoke($null, @($ydep)))

    # ---- info ----
    $info = $Y.GetMethod('GetInfo').Invoke($null, @($zoo, $null))
    Check 'title read' ($info.Title -eq 'Me at the zoo') $info.Title
    $hs = @($info.Qualities | ForEach-Object { $_.Height })
    Check 'qualities listed, MP3 last' ($hs.Count -ge 2 -and $hs[-1] -eq 0 -and $hs -contains 240) ($hs -join ',')

    # ---- downloads (progress callbacks run on yt-dlp's output thread, so none from PowerShell) ----
    $mp4 = $Y.GetMethod('Download').Invoke($null, @($zoo, 240, $T, $null, $null))
    Check 'mp4 saved' ((Test-Path -LiteralPath $mp4) -and $mp4.EndsWith('.mp4')) $mp4
    $p = $FF.GetMethod('Probe').Invoke($null, @([string]$mp4))
    Check 'mp4 is 240p with sound' ($p.Height -le 240 -and $p.Height -gt 0 -and $p.HasAudio) "$($p.Width)x$($p.Height) audio=$($p.HasAudio)"
    $mp4b = $Y.GetMethod('Download').Invoke($null, @($zoo, 240, $T, $null, $null))
    Check 'second copy never overwrites' ($mp4b -ne $mp4 -and $mp4b -like '* (2).mp4' -and (Test-Path -LiteralPath $mp4)) (Split-Path $mp4b -Leaf)
    $mp3 = $Y.GetMethod('Download').Invoke($null, @($zoo, 0, $T, $null, $null))
    Check 'mp3 saved' ((Test-Path -LiteralPath $mp3) -and $mp3.EndsWith('.mp3') -and (Get-Item -LiteralPath $mp3).Length -gt 50000) $mp3
    Check 'no temp folders left' (@(Get-ChildItem $env:TEMP -Directory -Filter 'Konbini-yt-*').Count -eq 0)

    # ---- cancel: nothing saved, no yt-dlp left running ----
    $before = @(Get-ChildItem -LiteralPath $T -File).Count
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $stopped = $false
    try { $null = $Y.GetMethod('Download').Invoke($null, @('aqz-KE-bpKQ', 1080, $T, $null, [Func[bool]]{ $sw.ElapsedMilliseconds -gt 4000 })) }
    catch { $stopped = $_.Exception.InnerException -is [OperationCanceledException] }
    Start-Sleep 1
    Check 'cancel stops the download' $stopped
    Check 'cancel saves nothing' (@(Get-ChildItem -LiteralPath $T -File).Count -eq $before)
    Check 'no yt-dlp left running' (@(Get-Process yt-dlp -ErrorAction SilentlyContinue).Count -eq 0)

    # ---- page ----
    $V = $asm.GetType('Konbini.YtDownloaderView')
    $V.GetField('FolderOverride').SetValue($null, [string]$T)
    $form = New-Object Windows.Forms.Form; $form.Size = New-Object Drawing.Size 900, 700
    $view = [Activator]::CreateInstance($V); $form.Controls.Add($view); $form.Show(); Pump 300
    $bf = [Reflection.BindingFlags]'NonPublic,Instance'
    $link = $V.GetField('link', $bf).GetValue($view); $qual = $V.GetField('quality', $bf).GetValue($view)
    $link.Text = 'not a link'; $view.GetInfo(); Pump 100
    $link.Text = "https://www.youtube.com/watch?v=aqz-KE-bpKQ"; $view.SaveThumbnail()
    Check 'thumbnail without Get video' ((WaitFor { -not $view.Busy } 30000) -and $V.GetField('status', $bf).GetValue($view).Text -like 'Saved *thumbnail.jpg (1*') $V.GetField('status', $bf).GetValue($view).Text
    Check 'download waits for Get video' (-not $V.GetField('downloadBtn', $bf).GetValue($view).Enabled)
    Check 'bad link explained' ($V.GetField('status', $bf).GetValue($view).Text -like "*doesn't look like*")
    $link.Text = "https://youtu.be/$zoo"; $view.GetInfo()
    Check 'page shows the video' (WaitFor { -not $view.Busy -and $V.GetField('saveCard', $bf).GetValue($view).Visible } 60000) $V.GetField('title', $bf).GetValue($view).Text
    Check 'thumbnail shown' ($V.GetField('thumb', $bf).GetValue($view).Image -ne $null)
    $view.SaveThumbnail()
    Check 'thumbnail saved at full size' (WaitFor { -not $view.Busy } 30000) $V.GetField('status', $bf).GetValue($view).Text
    $tj = @(Get-ChildItem -LiteralPath $T -Filter '* thumbnail.jpg')
    $ti = if ($tj.Count) { [Drawing.Image]::FromFile($tj[0].FullName) }
    Check 'thumbnail is the largest one' ($ti -ne $null -and $ti.Width -ge 480) "$($ti.Width)x$($ti.Height)"
    if ($ti) { $ti.Dispose() }
    for ($i = 0; $i -lt $qual.Items.Count; $i++) { if ($qual.Items[$i].Height -eq 0) { $qual.SelectedIndex = $i } }
    $view.StartDownload(); Pump 200
    Check 'busy while downloading' $view.Busy
    Check 'page download finishes' (WaitFor { -not $view.Busy } 120000) $V.GetField('status', $bf).GetValue($view).Text
    Check 'page saved the mp3' ($V.GetField('status', $bf).GetValue($view).Text -like 'Saved *.mp3*')
    $form.Close(); $form.Dispose()
    $V.GetField('FolderOverride').SetValue($null, $null)
} finally {
    Remove-Item -LiteralPath $T -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:fail) { Write-Host "$script:fail check(s) failed" -ForegroundColor Red; exit 1 } else { Write-Host 'All YouTube Downloader checks passed.' }

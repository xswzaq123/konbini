# Free Games tests. Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tests\freegames.ps1 [-offline]
# Needs dist\Konbini.exe built first. -offline skips the one real request to GamerPower.
param([switch]$offline)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\dist\Konbini.exe").Path)
$GP = $asm.GetType('Konbini.Games.GamerPower'); $GT = $asm.GetType('Konbini.GameTile'); $ST = $asm.GetType('Konbini.Settings')
$fail = 0
$HD = Join-Path $env:TEMP ("konbini-fg-" + [guid]::NewGuid().ToString('N').Substring(0,8)); $GP.GetField('RootOverride').SetValue($null, $HD)
function Check($name, $ok, $detail) { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail" -ForegroundColor Red; $script:fail++ } }

$sample = @'
[{"id":1,"title":"Zi (Epic Games) Giveaway","worth":"$8.99","thumbnail":"https:\/\/www.gamerpower.com\/offers\/1\/a.jpg","description":"d","instructions":"i","open_giveaway_url":"https:\/\/www.gamerpower.com\/open\/zi","published_date":"2026-12-07 11:29:39","type":"Game","platforms":"PC, Epic Games Store","end_date":"2026-12-14 23:59:00","users":2600,"status":"Active","gamerpower_url":"https:\/\/www.gamerpower.com\/zi"},
 {"id":2,"title":"Some Pack (Ubisoft) Giveaway","worth":"N\/A","thumbnail":"https:\/\/evil.example\/x.jpg","description":"","instructions":"","open_giveaway_url":"http:\/\/www.gamerpower.com\/open\/p","published_date":"2026-12-08 10:00:00","type":"DLC","platforms":"PC, Ubisoft","end_date":"N\/A","users":5,"status":"Active","gamerpower_url":"https:\/\/www.gamerpower.com\/p"},
 {"id":3,"title":"Old (Steam) Giveaway","worth":"$1","thumbnail":"","description":"","instructions":"","open_giveaway_url":"https:\/\/www.gamerpower.com\/open\/o","published_date":"2026-01-01 00:00:00","type":"Game","platforms":"PC, Steam","end_date":"N\/A","users":1,"status":"Expired","gamerpower_url":""},
 {"id":4,"title":"Cosy (GOG) Giveaway","worth":"$19.99","thumbnail":"","description":"","instructions":"","open_giveaway_url":"https:\/\/www.gamerpower.com\/open\/c","published_date":"2026-12-01 00:00:00","type":"Game","platforms":"PC, GOG, DRM-Free","end_date":"2026-12-20 23:59:00","users":1,"status":"Active","gamerpower_url":""},
 {"id":5,"title":"Pad (Xbox) Giveaway","worth":"$5","thumbnail":"","description":"","instructions":"","open_giveaway_url":"https:\/\/www.gamerpower.com\/open\/x","published_date":"2026-12-01 00:00:00","type":"Game","platforms":"Xbox Series X|S, Nintendo Switch","end_date":"N\/A","users":1,"status":"Active","gamerpower_url":""}]
'@
$list = $GP.GetMethod('Parse').Invoke($null, @($sample))
Check 'expired giveaways are dropped' ($list.Count -eq 4) "$($list.Count)"
$zi = $list[0]
Check 'name without store and Giveaway' ($zi.Name -eq 'Zi') $zi.Name
Check 'worth and end date' ($zi.WorthValue -eq 8.99 -and $zi.Ends -eq [datetime]'2026-12-14 23:59:00') ''
Check 'N/A worth is 0, no end date' ($list[1].WorthValue -eq 0 -and $list[1].Ends -eq $null) ''
Check 'other hosts and http are refused' ($list[1].ThumbUrl -eq '' -and $list[1].OpenUrl -eq '' -and $list[1].PageUrl -ne '') ''
Check 'SafeUrl only keeps gamerpower https' ($GP.GetMethod('SafeUrl').Invoke($null, @('https://www.gamerpower.com/x')) -ne '' -and $GP.GetMethod('SafeUrl').Invoke($null, @('file:///C:/Windows/notepad.exe')) -eq '' -and $GP.GetMethod('SafeUrl').Invoke($null, @('https://www.gamerpower.com.evil.example/')) -eq '') ''
$on = $GP.GetMethod('OnStore')
Check 'store filters' ($on.Invoke($null, @($zi, 'Epic Games Store')) -and -not $on.Invoke($null, @($zi, 'Steam')) -and $on.Invoke($null, @($list[1], 'Ubisoft')) -and $on.Invoke($null, @($list[2], 'GOG')) -and $on.Invoke($null, @($list[2], 'DRM-Free')) -and $on.Invoke($null, @($list[3], 'Xbox')) -and $on.Invoke($null, @($list[3], 'Switch')) -and $on.Invoke($null, @($zi, ''))) ''
$so = $GP.GetMethod('StoresOf').Invoke($null, @($list[2])); $names = @($so | % { $GP.GetField('Stores').GetValue($null)[$_][2] })
Check 'badges for GOG + DRM-free' (($names -join ',') -eq 'GOG,DRM-FREE') ($names -join ',')
$aw = $GP.GetMethod('Parse').Invoke($null, @('[{"id":9,"title":"X Playtest Steam Key Giveaway","worth":"N/A","thumbnail":"","description":"d","instructions":"2. Log in to your free Alienware Arena account","open_giveaway_url":"https://www.gamerpower.com/open/x","published_date":"2026-12-01 00:00:00","type":"Early Access","platforms":"PC, Steam","end_date":"N/A","users":1,"status":"Active","gamerpower_url":""}]'))[0]
Check 'Alienware key: listed as Alienware, not Steam' ($aw.Via -eq 'Alienware Arena' -and -not $on.Invoke($null, @($aw, 'Steam')) -and $on.Invoke($null, @($aw, '@Alienware Arena'))) ''
$awb = @($GP.GetMethod('StoresOf').Invoke($null, @($aw)) | % { $GP.GetField('Stores').GetValue($null)[$_][2] }); Check 'Alienware badge only' (($awb -join ',') -eq 'ALIENWARE') ($awb -join ',')
Check 'DLC is not a game' (-not $GP.GetMethod('IsGame').Invoke($null, @($list[1])) -and $GP.GetMethod('IsGame').Invoke($null, @($zi))) ''
Check 'was-paid split' ($GP.GetMethod('WasPaid').Invoke($null, @($zi)) -and -not $GP.GetMethod('WasPaid').Invoke($null, @($list[1]))) ''
Check 'empty answer parses' ($GP.GetMethod('Parse').Invoke($null, @('{"status":0,"status_message":"No active giveaways"}')).Count -eq 0) ''
$err = $null; try { $GP.GetMethod('Parse').Invoke($null, @('<html>')) } catch { $err = $_.Exception.InnerException }; Check 'garbage gives a friendly error' ($err -is [IO.InvalidDataException]) ''

$now = [datetime]'2026-12-08 12:00'; $et = $GT.GetMethod('EndText')
Check 'end texts' ($et.Invoke($null, @([Nullable[datetime]]$null, $now)) -eq 'No end date' -and $et.Invoke($null, @([Nullable[datetime]]'2026-12-08 23:00', $now)) -eq 'Ends today' -and $et.Invoke($null, @([Nullable[datetime]]'2026-12-09 23:00', $now)) -eq 'Ends tomorrow' -and $et.Invoke($null, @([Nullable[datetime]]'2026-12-12 23:00', $now)) -eq 'Ends in 4 days' -and $et.Invoke($null, @([Nullable[datetime]]'2026-12-07 23:00', $now)) -eq 'Ending now') ''

# History: a giveaway that leaves the feed stays, marked ended; one past its end date is ended too.
$now = [datetime]'2026-12-10 12:00'; $wh = $GP.GetMethod('WithHistory')
$r1 = $wh.Invoke($null, @($list, $now))
Check 'first run: nothing ended' (@($r1 | ? { $_.Ended }).Count -eq 0) ''
$fewer = $GP.GetMethod('Parse').Invoke($null, @($sample)); [void]$fewer.RemoveAll({ param($g) $g.Id -eq 4 })
$r2 = $wh.Invoke($null, @($fewer, [datetime]'2026-12-15 12:00'))
$cosy = $r2 | ? { $_.Id -eq 4 }; $zi2 = $r2 | ? { $_.Id -eq 1 }
Check 'left the feed: kept, ended' ($cosy -ne $null -and $cosy.Ended) "$($r2.Count)"
Check 'past its end date: ended' ($zi2.Ended -and $zi2.EndedAt -eq [datetime]'2026-12-14 23:59:00') ''
$r3 = $wh.Invoke($null, @($fewer, [datetime]'2027-02-01'))
Check 'ended over 30 days ago: dropped' (-not ($r3 | ? { $_.Id -eq 4 })) ''

# Upcoming (Epic): only 0%-price offers that haven't started; links and covers only on Epic's hosts.
$EF = $asm.GetType('Konbini.Games.EpicFree')
$epic = '{"data":{"Catalog":{"searchStore":{"elements":[' +
  '{"title":"Mystery Game 1","description":"m","keyImages":[{"type":"OfferImageWide","url":"https://cdn1.epicgames.com/offer/x/wide.jpg"}],"productSlug":null,"catalogNs":{"mappings":[]},"price":{"totalPrice":{"fmtPrice":{"originalPrice":"0"}}},"promotions":{"promotionalOffers":[],"upcomingPromotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-10T16:00:00.000Z","endDate":"2026-12-17T16:00:00.000Z","discountSetting":{"discountPercentage":0}}]}]}},' +
  '{"title":"Half Off","keyImages":[],"catalogNs":{"mappings":[{"pageSlug":"half-off"}]},"price":{"totalPrice":{"fmtPrice":{"originalPrice":"$9.99"}}},"promotions":{"upcomingPromotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-10T16:00:00.000Z","endDate":"2026-12-17T16:00:00.000Z","discountSetting":{"discountPercentage":50}}]}]}},' +
  '{"title":"Named","keyImages":[{"type":"Thumbnail","url":"https://evil.example/a.jpg"}],"catalogNs":{"mappings":[{"pageSlug":"named-game"}]},"price":{"totalPrice":{"fmtPrice":{"originalPrice":"$19.99"}}},"promotions":{"upcomingPromotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-10T16:00:00.000Z","endDate":"2026-12-17T16:00:00.000Z","discountSetting":{"discountPercentage":0}}]}]}},' +
  '{"title":"Already Started","keyImages":[],"catalogNs":{"mappings":[]},"price":{"totalPrice":{"fmtPrice":{"originalPrice":"$5"}}},"promotions":{"upcomingPromotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-01T16:00:00.000Z","endDate":"2026-12-17T16:00:00.000Z","discountSetting":{"discountPercentage":0}}]}]}}]}}}}'
$ups = $EF.GetMethod('Parse').Invoke($null, @($epic, [datetime]::SpecifyKind([datetime]'2026-12-08 12:00', 'Utc')))
Check 'upcoming: free and not started only' ($ups.Count -eq 2) "$($ups.Count)"
$mg = $ups | ? { $_.Title -eq 'Mystery Game 1' }; $ng = $ups | ? { $_.Title -eq 'Named' }
Check 'mystery: free-games page, Epic cover, no price' ($mg.OpenUrl -eq 'https://store.epicgames.com/en-US/free-games' -and $mg.ThumbUrl -like 'https://cdn1.epicgames.com/*' -and $mg.Worth -eq '' -and $mg.Upcoming) ''
Check 'named: store page, other cover host refused' ($ng.OpenUrl -eq 'https://store.epicgames.com/en-US/p/named-game' -and $ng.ThumbUrl -eq '' -and $ng.WorthValue -eq 19.99) ''

# Off by default; turning it on is remembered separately from the disabled list.
$en = $ST.GetField('EnabledTools').GetValue($null); $saved = @($en)
$en.Clear(); Check 'off by default' (-not $ST.GetMethod('IsEnabled', [Type[]]@([string])).Invoke($null, @('Free Games'))) ''
$ST.GetMethod('SetEnabled').Invoke($null, @('Free Games', $true)); Check 'can be turned on' ($ST.GetMethod('IsEnabled', [Type[]]@([string])).Invoke($null, @('Free Games'))) ''
$en.Clear(); foreach ($n in $saved) { [void]$en.Add($n) }

# The page, fed from the sample.
$EF.GetField('FeedOverride').SetValue($null, $epic); $GP.GetField('FeedOverride').SetValue($null, $sample); $asm.GetType('Konbini.FreeGamesView').GetField('NoCovers').SetValue($null, $true)
$form = New-Object Windows.Forms.Form; $form.Size = '900,600'
$v = [Activator]::CreateInstance($asm.GetType('Konbini.FreeGamesView')); $form.Controls.Add($v); $form.Show()
$sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt 3000 -and $v.Shown -eq $null) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -m 20 }
Check 'page lists full games by default' ($v.Shown.Count -eq 3) "$($v.Shown.Count)"
Check 'ending soonest first' ($v.Shown[0].Name -eq 'Zi') $v.Shown[0].Name
$NP = [Reflection.BindingFlags]'NonPublic,Instance'; $show = $v.GetType().GetField('show', $NP).GetValue($v)
$fgs = $ST.GetField('FreeGameStores').GetValue($null); $savedStores = @($fgs)
$show.SelectedIndex = 2; $v.SetTab($false, $true); $v.PickStores([string[]]@('Ubisoft'))
Check 'free releases tab: Ubisoft DLC with no price' ($v.Shown.Count -eq 1 -and $v.Shown[0].Name -eq 'Some Pack') ''
$v.SetTab($true, $true); $v.PickStores([string[]]@('Epic Games Store', 'GOG'))
Check 'multi-select: Epic + GOG' ($v.Shown.Count -eq 2) "$($v.Shown.Count)"
$v.PickStores([string[]]@($GP.GetField('Stores').GetValue($null) | % { $_[0] }))
Check 'every store ticked = all stores' ($fgs.Count -eq 0 -and $v.Shown.Count -eq 3) ''
$fgs.Clear(); foreach ($n in $savedStores) { [void]$fgs.Add($n) }
$EF.GetField('FeedOverride').SetValue($null, $null); $form.Close(); $GP.GetField('FeedOverride').SetValue($null, $null); Remove-Item -Recurse -Force $HD -ErrorAction SilentlyContinue

if (-not $offline) {
  $live = $GP.GetMethod('Fetch').Invoke($null, $null)
  Check 'live feed from GamerPower' ($live.Count -gt 0) "$($live.Count) giveaways"
}
if ($fail) { Write-Host "$fail FAILED" -ForegroundColor Red; exit 1 } else { Write-Host 'All Free Games tests passed' -ForegroundColor Green }

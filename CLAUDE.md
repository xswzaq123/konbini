# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Konbini is a Windows-only desktop app (Windows 10/11) that hosts a growing library of tools: Image Resizer, Image Compressor, Image Upscaler, Background Remover, File Converter, Video Compressor, Video Trimmer, Video to GIF, Vertical Reframe, Video Upscaler, Audio Cleanup, YouTube Downloader, Merge PDF, Compress PDF, Image to PDF, Extract Text, Thumbnail Helper, Colour Picker, Icon Maker, QR Code Maker and Free Games, plus a separate Notes workspace. **Hard rule: the user must never have to install anything.** Use only what ships with Windows: .NET Framework 4.x, GDI+ and the Windows Runtime APIs. Don't add NuGet packages, native DLLs or external executables. **The exception is the dependency manager** (approved by the user): small dependencies are embedded in the exe, and large ones (ffmpeg, yt-dlp and the Standard, High and Max background models) are downloaded on first use, after the user agrees. See "External dependencies" below. Don't target mobile or the browser.

## Commands

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1          # -> dist\Konbini.exe
powershell -NoProfile -ExecutionPolicy Bypass -File package.ps1        # -> dist\release\Konbini-Setup-<v>.exe + Konbini-<v>-portable.zip
powershell -NoProfile -ExecutionPolicy Bypass -File tests\smoke.ps1    # UI tests (resize/compress/thumbnails/lock/settings)
powershell -MTA -NoProfile -ExecutionPolicy Bypass -File tests\convert.ps1   # converter tests; -MTA is required (WinRT)
powershell -NoProfile -ExecutionPolicy Bypass -File tests\edge.ps1 <folder with a sample image>   # locked/read-only/Unicode/overwrite/close-mid-run
```
`tests\upscale.ps1` (run with `-MTA`; add `-cpu` to test without a GPU) covers the AI and Fast upscalers.

**Video Compressor / ffmpeg:**
- ffmpeg is a downloadable dependency (`Registry.Ffmpeg`): the gyan.dev essentials 9.1 zip from GitHub, which includes libx264, libx265 and AAC (GPL). It is pinned in `tools\ffmpeg.txt`.
- `Ffmpeg.Run` and `Ffmpeg.Probe` hold `DepManager.Acquire` for as long as the process runs, and every process goes into a kill-on-close Job Object.
- `Ffmpeg.Probe` parses `ffmpeg -i`, because ffprobe isn't shipped. Before ffmpeg is installed, the tool's `Describe` falls back to WinRT `GetVideoPropertiesAsync`.
- `VideoCompress.Templates` holds the quick templates. `BuildArgs` never upscales, forces `yuv420p` and `+faststart`, tags H.265 output as `hvc1`, and does two-pass encodes for the target-size modes.
- `tests\videocompress.ps1` installs ffmpeg from `models\ffmpeg.exe` if that file is present (it isn't embedded, and is only kept for tests), and otherwise downloads it.

**Video Trimmer** (`src\Video\Trim.cs`, `src\Video\PreviewPlayer.cs`, `src\Tools\VideoTrimmer.cs`):
- **Preview player:** ffmpeg decodes scaled BGRA frames (at most 960×540, 30 fps) and 48 kHz PCM to pipes. The sound plays through winmm `waveOut` (`WaveOut` class), and its play position is the clock the frames follow. Without sound or an audio device, a stopwatch is the clock. Scrubbing decodes single frames, and the newest request wins. `Frame`/`Ended` fire on worker threads.
- **Layout:** the editor sits beside the list via `BatchImagePanel.SetSidePane`. In/Out are kept per file and shown in the Result column.
- **Modes:** Lossless (`-c copy`, keeps the container, starts at the keyframe at or before In) and Precise (H.264/AAC MP4, frame-exact).
- **Tests:** `tests\videotrim.ps1`. Events raised on worker threads are counted with `Register-ObjectEvent`; `Add-Type` can't reference the exe.
- **Column fitting:** `FitColumns` shrinks columns towards their preferred width (stored in `Column.Tag`) and hides middle columns in narrow lists. Set `Tag` when changing a column's width.

**Video to GIF** (`src\Video\Gif.cs`, `src\Tools\VideoToGif.cs`):
- **Range picking** reuses the trimmer's editor through `TrimEditor.Attach`. New videos start with their first 5 s selected.
- **GIF** uses a one-command two-pass palette (`palettegen` with `stats_mode=diff`, then `paletteuse` with `sierra2_4a` dithering). The stream is selected inside the filter graph: adding `-map` too gives the gif muxer two streams. **WebP** uses `libwebp_anim`.
- **Size target:** if the result is too big, it's redone smaller (frame rate, then width, and quality for WebP), up to 6 tries; the smallest result is kept.
- **Tests:** `tests\videogif.ps1`. ffmpeg can't decode animated WebP, so the test reads its RIFF/VP8X/ANMF chunks.

**Vertical Reframe** (`src\Video\Reframe.cs`, `src\Tools\VerticalReframe.cs`):
- **Shapes:** 9:16, 1:1, 4:5 or 16:9, at 1080p or 720p.
- **Fill modes:** Crop, a fixed window positioned per file (`Reframe.CropRect`); Blur, a quarter-size `boxblur` background plus an overlay; Bars, `pad`.
- **Crop window in the preview:** `TrimEditor.SetCropAspect` / `SetCropCenter` / `CropChanged`. The `VideoView` tells a drag from a click (`Clicked` toggles play).
- **Find subject** runs the embedded Lite background model on 3 frames and takes the weighted centre of the confident foreground.
- **Tests:** `tests\videoreframe.ps1` (`-MTA`) uses red/blue split clips, so output colour shows which side was kept.

**Video Upscaler** (`src\Video\VideoUpscale.cs`, `src\Tools\VideoUpscaler.cs`):
- **AI mode streams frames.** `Ffmpeg.StartPipe` decodes raw BGRA to stdout, `AiUpscaler.UpscaleFrame` upscales each frame, and a second ffmpeg reads frames on stdin, encodes the MP4 and copies the source audio. Three threads joined by bounded queues; no temp images.
- **Fast mode** is a single ffmpeg Lanczos `scale`.
- **Output limits:** `FitScale` keeps output within 4K in either orientation, and odd sizes are cropped to even for `yuv420p`.
- **Speed:** measured on an RTX 3050, about 200 ms per 384 px tile: 480p→2× ≈ 0.85 fps, 720p→2× ≈ 0.6 fps. "Preview a frame…" measures `MsPerTile` for time estimates and warns past 30 min.
- **Tests:** `tests\videoupscale.ps1` (`-MTA`, `-cpu` optional). In test scripts, a progress callback passed from PowerShell must only be invoked on the calling thread: AI mode does that, but Fast mode reports from ffmpeg's output thread, so pass `$null` there.

**Audio Cleanup** (`src\Video\AudioCleanup.cs`, `src\Tools\AudioCleanup.cs`):
- **Filter chain** (`AudioCleanup.Chain`): high-pass 80 Hz (rumble), `bandreject` at 50/60 Hz and 3 harmonics (hum), `adeclick` (slow, voice preset only), `afftdn` with `tn=1` (noise floor tracked automatically, no noise sample), and a voice polish of `acompressor`, `deesser` and a presence EQ.
- **Two-pass loudness:** pass 1 runs the chain plus `loudnorm` in measure mode through `Ffmpeg.RunCapture` (logs at info and returns the log tail with loudnorm's JSON). Pass 2 applies the measured values with `linear=true`. Targets: −14 (YouTube), −16 (podcast), −23 (broadcast), true peak −1.5. Near-silent input (below −70 LUFS) keeps its level.
- **Output:** video is `-c:v copy` (bit-identical), and the sound is AAC 192k. MP4/MOV/M4V/MKV are kept; other video containers become MKV. Audio keeps WAV/FLAC/MP3/M4A; anything else becomes M4A.
- **Preview:** `PreviewPcm` decodes 10 s (with 1 s of filter warm-up cut off) and plays it through `WaveOut`. Before/After/Stop; the newest request wins.
- **Speed** for a 10-minute file: music 7 s, video 9 s, voice 34 s (adeclick).
- **Tests:** `tests\audiocleanup.ps1`; `-speed` adds the timing.

**YouTube Downloader** (`src\Video\YtDlp.cs`, `src\Tools\YtDownloader.cs`):
- **yt-dlp** is a downloaded dependency (`Registry.YtDlp`, the single `yt-dlp.exe` from its GitHub release, Unlicense). YouTube changes often, so the pin needs bumping now and then: download the new exe, check it against the release's `SHA2-256SUMS`, then update URL, both hashes, size and the display name together.
- **Approved exception to the download rules:** on the user's click, yt-dlp fetches the video from YouTube's servers. Only an 11-character ID from a youtube.com/youtu.be link (`YtDlp.VideoId`) reaches the command line, after `--`, as a rebuilt `watch?v=` URL. Always pass `--ignore-config --no-plugin-dirs --no-cache-dir --no-playlist`.
- **Formats:** MP4 up to the picked height (`bv*[height<=H]+ba`, sorted to prefer H.264/AAC, merged by the downloaded ffmpeg), or MP3 (`-x`). It downloads into a temp folder, then moves the file into the chosen folder under a new name (`Unique`), so nothing is overwritten.
- **Page** (`YtDownloaderView`, implements `IBusy` so the busy guard covers it): Get video (Save card and folder always shown; Quality/Download appear after it) → thumbnail (via `ThumbPicks.FetchThumbnail`, i.ytimg.com only), title, qualities with sizes → Download/Cancel/Show in folder. No Home suggestion, since it takes links, not files.
- **Save thumbnail** (`SaveThumbnail`, beside Get video; works from the link alone, before or without Get video; the name comes from the known title, else `ThumbPicks.FetchTitle` via oEmbed, else the ID): the largest thumbnail from i.ytimg.com via `ThumbPicks.FetchThumbnailBytes` (maxresdefault → sddefault → hqdefault; a 120×90 reply is YouTube's "none" placeholder), saved as the original JPEG bytes, named `<title> thumbnail.jpg` through `Unique`. It doesn't use yt-dlp, so it isn't affected by YouTube's rate limits on yt-dlp.
- **Rate limits:** too many requests make YouTube answer 429 / "confirm you're not a bot"; `Friendly` says to wait. Don't hammer it in tests.
- **Tests:** `tests\ytdownloader.ps1` (`-offline` for link parsing and error wording only).

**Merge PDF** (`src\Convert\PdfMerge.cs`, `src\Tools\MergePdf.cs`):
- **Pages are copied, not re-rendered.** `PdfReader` reads xref tables, xref streams (Flate plus PNG predictors), object streams and `/XRefStm` hybrids. If the xref is damaged it rebuilds the object table by scanning for `N G obj`. Encrypted files are refused with a message.
- **Writing:** `MergeWriter` copies each picked page's reachable objects with a work queue (no recursion), renumbered, and streams them straight to the file. References to pages that weren't picked become `null`, so links don't drag in the rest of the source. Inherited `Resources`/`MediaBox`/`CropBox`/`Rotate` are copied onto each page. Optional bookmarks: one per file. Source bookmarks and forms aren't kept.
- **Batch panel merge mode:** `BatchImagePanel.ProcessAll` runs once with `OrderedFiles` (list order) instead of `Process` per file. `MoveSelected` / `SortByName` reorder the list (Alt+↑/↓ too).
- **Page ranges** (`PdfMerge.ParseRanges`): `1-3, 7, 10-`, backwards `5-1`, blank = all. Kept per file and shown in the Result column.
- **Home** suggests it only for two or more PDFs.
- **Tests:** `tests\pdfmerge.ps1` (`-MTA`) builds its own PDFs (classic, object-stream, damaged, encrypted) plus one from "Microsoft Print to PDF", and checks page order by rendering each page's colour.

**Compress PDF** (`src\Convert\PdfCompress.cs`, `src\Tools\CompressPdf.cs`):
- **Light / Recommended / Strong** copy the whole document with `MergeWriter.CopyWhole` (from the catalog and `/Info`, so bookmarks, links, forms and text are kept, and unused objects are dropped). `StreamTransform` re-encodes images and `StripJunk` drops `/Thumb` and `/PieceInfo`.
- **Images:** only 8-bit RGB/grey images (DeviceRGB/Gray, Cal*, ICCBased N=1/3) with no `/Mask`, `/Decode` or `/ImageMask` are touched. They're capped at 3000/2000/1400 px on the long side and saved as JPEG at quality 85/75/60. A Flate image is only turned into JPEG if `LooksLikePhoto` (many distinct colours), so line art and screenshots stay sharp. A replacement is kept only if it's at least 10% smaller.
- **Uncompressed streams** get Flate (`PdfCompress.Zlib`, which writes the zlib header and Adler-32 that PDF needs).
- **Maximum** renders each page at 150 dpi through Windows.Data.Pdf and writes JPEG pages with `PdfWriter.AddJpegPage(jpeg, px, px, ptW, ptH)`. Text stops being selectable; the UI says so.
- **Keep original:** if the result isn't smaller, no copy is written and the row says so.
- **Home** has a one-click Compress for PDFs.
- **Tests:** `tests\pdfcompress.ps1` (`-MTA`).

**Image to PDF** (`src\Convert\ImagePdf.cs`, `src\Tools\ImageToPdf.cs`):
- **Streaming writer:** pages go straight to disk, so big batches don't fill memory (`PdfWriter` keeps everything in memory, so don't use it here).
- **JPEGs are embedded unchanged** unless they have an EXIF rotation or are CMYK. Then they're re-encoded upright at quality 90. Grey JPEGs get `DeviceGray`.
- **Other formats:** transparency is flattened onto white. They're saved as JPEG if `PdfCompress.LooksLikePhoto`, otherwise lossless Flate.
- **Layout** (`ImagePdf.Layout`): A4/Letter (the default follows `RegionInfo.IsMetric`), landscape for wide images, fitted and centred inside the margin. "Same shape as each image" uses 150 dpi, kept between 300 and 1728 pt on the long side.
- **Combine** sets `BatchImagePanel.ProcessAll` in `BeforeRun`; unticked, `Process` makes one PDF per image.
- **Tests:** `tests\imagepdf.ps1` (`-MTA`).

**Extract Text** (`src\Convert\Ocr.cs`, `src\Tools\ExtractText.cs`):
- **OCR:** in-box `Windows.Media.Ocr`; `build.ps1` references `Windows.Globalization.winmd` for `Language`.
- **Languages** are the Windows language packs with OCR (`Ocr.Languages`, the user's preferred one first). If none is installed, the tool says where to add one.
- **Inputs:** images load with EXIF rotation and are scaled to fit `OcrEngine.MaxImageDimension`; small crops are enlarged up to 3× so letters are big enough. PDF pages are rendered at 300 dpi.
- **Text layout:** `Ocr.Arrange` rebuilds lines and paragraphs from word boxes. A blank line goes where the gap is over 1.8× the lower-median line gap (or 0.9 line heights), or where the text jumps back up into a new column. Multi-page files get `--- Page N ---` markers.
- **Output:** a `.txt` (UTF-8 with BOM) per file, or one `Extracted text.txt` via `ProcessAll`. Files with no text get no file. There's a text preview side pane with Copy, and an optional copy-to-clipboard when the run finishes.
- **Home** offers one-click "Get text" for images and PDFs.
- **Tests:** `tests\extracttext.ps1` (`-MTA`; skips if no OCR language is installed).

**Thumbnail Helper** (`src\Thumbs\ThumbAnalyzer.cs`, `ThumbStyle.cs`, `ThumbIdeas.cs`, `ThumbMaker.cs`, `src\Tools\ThumbnailHelper.cs`): an idea generator, not a checker.
- **Not a batch tool:** one image at a time. The view implements `IAcceptFiles`, which `MainForm.OpenToolWith` uses when a page has no `BatchImagePanel`.
- **Analysis** works on a 1280×720 centre-cropped canvas: OCR word boxes (`Ocr.Words`), faces (`FaceDetector`), the subject from the embedded Lite background model, and readability at the 168×94 sidebar size. `Judge` scores it; the UI shows this only as a "Readability check".
- **Looks** (`ThumbStyle`): a recipe (cut-out or not, subject placement, background mode, grade, text look, marks). `StyleLibrary.Genres` has 15 genre recipes; always create through `StyleLibrary.Make` (it stamps name and note). `StyleReader.Read` reads a look from an example thumbnail (subject from the Lite model, background, outline, colour stats, OCR text box and colours).
- **Ideas** (`IdeaEngine`): `Batch` jitters looks from the pool and pairs them with hooks (`Hooks.From(title, text)`: template text from numbers and key words in the title; the user's own text in about half); `MoreLike` jitters one idea's look. `Render` grades (colour transfer towards an example, gain capped 0.6–1.6), builds the background (a coarse clean plate fills the subject's old place so a moved cut-out leaves no ghost), places the cut-out, then draws text (words never split; colour flips if it would vanish) and marks. Renders run in parallel, so copy `r.Canvas` only under `lock` (GDI+ bitmaps aren't thread-safe). About 250 ms per 8.
- **Board:** New ideas makes 8 more; ideas marked Kept stay at the front. More like this inserts 4 right after the idea. Looks: Mix, one genre, or "Like my examples" (the picks, read once and cached in `refStyles`).
- **Old versions** (`ThumbMaker.Make`) are no longer shown but are still tested; their helpers are shared with the engine.
- **Preview** (`Card`) draws YouTube Home feed, Up next and big cards, dark or light, with the user's title, channel name and icon. The original is shown first. **Feed view** puts the chosen one at a random spot in a 3×3 grid. "Others" is made-up videos (`ThumbSamples`, drawn locally from a seed), the user's picks, or picks topped up with made-up ones.
- **Picks** (`ThumbPicks`): the user's own images, or YouTube videos added by pasting links. **Approved exception to the download rules:** only on the user's click, only an 11-character video ID taken from the link, and only from two fixed HTTPS hosts: `i.ytimg.com` (maxresdefault, falling back to hqdefault) and `www.youtube.com/oembed` (title and channel; optional). The final host after redirects must match, and downloads are capped at 4 MB and must decode as an image. They're cached in `<data>\thumbnail-picks\` with `picks.txt`, so the feed works offline; Clear deletes only the cached `yt-*` files. `RootOverride` is the test switch; `tests\thumbhelper.ps1 -offline` skips the real download. **Export** scales to 1920×1080; JPEG steps down from quality 92 until it's under 2 MB.
- **Card text** is drawn with `TextRenderer` (GDI ClearType) onto the opaque page colour; GDI+ `DrawString` looked blurry. Title, channel and theme changes redraw the card images in place (`RefreshCards`). Ctrl+V pastes a screenshot (saved to a temp folder deleted on close); the channel name and icon are remembered in the picks folder.
- **Tests:** `tests\thumbhelper.ps1` (`-MTA`).

**Colour Picker** (`src\Colours\ColourMath.cs`, `src\Tools\ColourPicker.cs`):
- **Eyedropper** (`ScreenEyedropper.Pick`): hides the owner window (Opacity 0), freezes a screenshot of the virtual screen, and shows it full-screen with a magnifier. Click or Enter picks; Esc or right-click cancels; arrow keys move one pixel. The app isn't DPI-aware, so `Pick` switches its thread to per-monitor DPI awareness (`SetThreadDpiAwarenessContext`) while capturing and showing it, to get real pixels.
- **Colour maths** (`ColourUtil`): parse hex/short hex/rgb()/hsl(), HSL/HSV, the copy formats, WCAG contrast and grade.
- **Palettes** (`Palettes`): colour-wheel rules, a 50–900 scale, light and dark UI themes (the accent is nudged until it has 3:1 on the background), seeded random ideas ("New ideas" reseeds), and an image's main colours by k-means on a ≤96 px copy.
- **Page:** values are clicked to copy; a strip colour is clicked to copy and double-clicked to use. `Swatch`/`PaletteStrip` paint their own colours, because `Theme.Apply` resets `BackColor`. The colour card sets its height from its body (as an AutoSize card it measured too tall), and the image card keeps at least 220 px, with the left column scrolling below that.
- **Recent colours** go to `recent-colours.txt` in the data folder; `ColourPickerView.RootOverride` is the test switch.
- **Tests:** `tests\colourpicker.ps1`.

**Icon Maker** (`src\Icons\IconMaker.cs`, `src\Tools\IconMaker.cs`):
- **Master first:** `MakeMaster` builds one 1024 px image: trim empty edges (`Content`: transparent, or flat corner colour), fit or fill, padding, optional background, then an antialiased alpha mask for Rounded/Circle (GDI+ clipping isn't antialiased). Letters mode draws 1–3 letters as a path at 62% of the box.
- **Sizes** come from `Scale`: halving steps through premultiplied ARGB (no dark fringes on transparent edges), plus a light unsharp mask at 48 px and below.
- **Output** (`WriteAll`) only goes into a new folder (`"<name> icons"`, then `" (2)"`…); it throws if the folder exists.
  - `app.ico`: 16–256 px, PNG-compressed entries, written by hand.
  - The favicon set: `favicon.ico` (16/32/48), 16/32 PNGs, an opaque 180 px apple-touch-icon, the 192/512 android icons, `site.webmanifest` and `favicon-snippet.html`.
  - Optional PNGs from 16 to 1024 px.
- **Preview** (`IconPreview`) draws each size at real pixels on light and dark, in browser tabs and on a taskbar; sizes are never drawn scaled. It warns when the picture is under 256 px.
- **Layout:** the cards are sized from their bodies (`FitCard`), the same AutoSize fix as Colour Picker.
- **Tests:** `tests\iconmaker.ps1`.

**QR Code Maker** (`src\Qr\QrCode.cs`, `src\Qr\QrRender.cs`, `src\Tools\QrMaker.cs`):
- **Encoder** is hand-written to ISO/IEC 18004: one numeric, alphanumeric or UTF-8 byte segment, smallest version, Reed-Solomon over GF(256), all 8 masks scored. Checked bit for bit against Python's `qrcode` and decoded by zxing (versions 1–40, all levels). `segno` differs only by an optional pad byte.
- **Payloads** (`QrPayload`): `WIFI:` (escapes `\ ; , : "`), `mailto:`, `tel:`, `SMSTO:`.
- **Render:** Square / Rounded / Dots, 4-module quiet zone, transparent option. A logo forces High ECC and clears whole modules (`LogoShare` 0.22). SVG merges square runs into one path; a logo goes in as base64 PNG.
- **Page:** live preview (120 ms debounce) with warnings for low contrast, inverted colours, dense codes, a missing `https://`.
- **Tests:** `tests\qrcode.ps1`.

**Free Games** (`src\Games\GamerPower.cs`, `src\Tools\FreeGames.cs`), category Other, **off by default** (`Settings.DefaultOff`):
- **Source:** the GamerPower feed (`https://www.gamerpower.com/api/giveaways`), fetched whole and filtered locally. **Approved exception to the download rules:** only when the page is first shown or on Refresh, only HTTPS from `www.gamerpower.com` (the final host after redirects too), size-capped; covers come from the same host and must decode as images. `SafeUrl` drops any link not on that host.
- **Stores** (`GamerPower.Stores`): Steam, Epic, GOG, Ubisoft, EA, Battle.net, itch.io, DRM-free, PlayStation, Xbox, Switch, Android, iOS, VR, matched against the feed's `platforms`. Expired entries are dropped.
- **Key sites:** `Giveaway.Via` is "Alienware Arena" when GamerPower's instructions or description mention Alienware (the key is claimed there with a free account and reward points, even if it redeems on Steam). Such giveaways are listed only under the Alienware Arena store (match `@Alienware Arena`), never under the key's store, and show "Alienware · Steam key".
- **Page:** self-painted `GameTile`s in a wrapping grid (no horizontal scroll); clicking one opens the GamerPower link in the browser. Konbini never claims games or signs in to stores.
- **Tabs:** "Free to keep" (`GamerPower.WasPaid`: the feed gives a price) and "Free releases" (price "N/A": playtests, betas, free-to-play). Counts follow the store and Show filters. `SetTab` is the test hook.
- **Upcoming tab** (`src\Games\EpicFree.cs`): GamerPower lists nothing before it starts, so upcoming games come from Epic's own free-games feed (`store-site-backend-static-ipv4.ak.epicgames.com`), only 0%-price offers not yet started. Covers only from `cdn1.epicgames.com`, links only to `store.epicgames.com` (`GamerPower.ImageHosts` / `OpenHosts`). A failed Epic fetch just leaves the tab empty. Steam free weekends aren't listed: no keyless public Steam source has them. Test switch `EpicFree.FeedOverride`.
- **Store badges** are drawn (brand-colour pill with the store name from `Stores[i][2..3]`), not logo files. **Stores filter** is a multi-select checklist (`Theme.Menu`, stays open while ticking); picks are saved in `Settings.FreeGameStores` with `Settings.SaveQuietly` (no `Changed`, so the app isn't re-themed). None or all ticked = all stores. `PickStores` is the test hook.
- **Ended giveaways:** the feed only lists live ones, so `GamerPower.WithHistory` keeps `<data>\free-games\history.json` (written via temp + `File.Replace`). A giveaway that leaves the feed, or whose end date passed, gets `EndedAt` and is shown for 30 days after the live ones: dimmed cover, red ENDED pill, "Ended 5 Dec". "Show ended" hides them; tab counts are live only. `RootOverride` is the test switch.
- **Official logos:** PNGs in `assets\stores\<key>.png` (key = `GamerPower.LogoKey`, e.g. `battlenet`) are embedded by `build.ps1` as `Konbini.store.<key>.png` and drawn before the name in the badge (`GamerPower.Logo`). 10 marks ship, from Simple Icons 16.40.0 (CC0), rendered white and tinted to the badge text. Xbox and Switch have none (removed from Simple Icons at the owners' request; don't source them elsewhere). See `assets\stores\README.txt` and THIRD-PARTY-NOTICES.
- **Tests:** `tests\freegames.ps1` (`-offline` skips the one live request; `FeedOverride` and `NoCovers` are the test switches).

**Notes workspace** (`src\Notes\`, `src\Workspaces.cs`), a second workspace beside Tools, **off by default** (`Settings.NotesName` in `DefaultOff`; turned on in Settings → Workspaces):
- **Switch:** `WorkspaceSwitch` (Tools | Notes) sits under the brand and is hidden while Notes is off. `MainForm.SwitchWorkspace` hides the tool sidebar controls (`toolSide`), shows `NotesWorkspace.Sidebar` (child index 0, so it fills), and remembers the last tool. `ApplyWorkspaceSettings` goes back to Tools and disposes the workspace when Notes is turned off. `Settings.LastWorkspace` restores it at start-up.
- **Vault** (`Vault.cs`): any folder (`Settings.NotesVault`); notes are `.md`. `Full` refuses paths outside the vault. `Write` goes through `.konbini-tmp` + `File.Replace` and refuses read-only files. Create/Rename/Move never overwrite ("name 2"). Delete is `Trash` into `.konbini\trash`. `Watch` raises `ChangedOutside` (on a worker thread) and ignores Konbini's own writes for 3 s. `CloudFolders` suggests Dropbox/Google Drive/OneDrive folders; there's no sign-in yet.
- **Model** (`NoteDoc.cs`): blocks (paragraph, H1–3, bullet, numbered, to-do, quote, code, divider, Raw) with one immutable `TextStyle` per character (bold, italic, strike, code, link, colour, highlight). `Block.Touch()` clears `Source` and bumps `Version` (the editor's layout cache key).
- **Markdown** (`MarkdownIO.cs`): unchanged blocks are written from their original `Source`, so opening and saving a note made elsewhere is byte-identical. Colour is `<span style="color:#…">`, highlight `==x==` or `<mark>`, wiki links `[[Note|label]]`. The note's look is in front matter (`konbini-font`, `-size`, `-text`, `-background`, `-accent`); other front matter is kept. Tables, HTML and `konbini-*` fences are kept as Raw blocks (phases 2–4 will render kanban/drawing/blocks from those fences).
- **Editor** (`Editor\DocView.cs`): one self-painted control. It measures with `TextRenderer` **on a bitmap's DC** (`mg`); measuring without a DC adds ~9 px per piece and spreads words apart. Markdown typed at a line start or around words becomes formatting. Undo is whole-document snapshots, with typing grouped. Copy puts plain text plus Markdown (`Konbini.Markdown`) on the clipboard. Wiki links open on click, web links on Ctrl+click (http/https/mailto only).
- **Page** (`NotesWorkspace.cs`): a toolbar (block kind `FlatCombo`, B/I/S/code, colour and highlight menus, link, clear, Note style), autosave 1 s after typing stops (`Flush` also runs on switching notes or workspaces and on close), backlinks, and search off the UI thread.
- **Tests:** `tests\notes.ps1` (round-trips, typing/undo, vault operations, on/off, drawings; `-shots <folder>` also saves dark and light screenshots).

**Notes drawing** (`src\Notes\Draw\`, `src\Notes\Editor\DocView.Draw.cs`), phase 2:
- **Format:** a `BlockKind.Drawing` block (an "atom" like Divider: `Block.IsAtom`, empty `Text`) whose JSON is in `Block.Data`, in a `konbini-drawing` fence: `v`, `id`, `width`, `height`, and `items` (`t` = stroke, rect, roundrect, ellipse, line, arrow, text; list order is stacking order). Colours are `#rrggbb`, `auto` (the note's text colour) or empty. Connectors keep `fromId`/`toId`; their ends are computed (`DrawModel.Ends`) on the shape's outline, so they follow a moved shape. A drawing whose JSON can't be parsed (`GetModel()` null) is shown as a notice and written back untouched.
- **Picture for other apps:** `DrawAssets.Sync` (called by `NotesWorkspace.Flush` before writing) writes `assets\<note>-drawing-<id>.svg` through `Vault.Write` for drawings edited since they were read, and sets `Block.Image` (`![](assets/…svg)`), which `MarkdownIO` writes right after the fence and absorbs when reading. Unedited drawings keep their `Source`, so they round-trip byte for byte. Old SVGs are never deleted; a pasted copy gets a new `id`.
- **Editing:** `DrawCanvas` (one per open drawing; `DocView.ActivateDrawing`) works on the cached `Block.GetModel()` directly. A step calls `BeginEdit` (= `Checkpoint`, a snapshot of the old JSON) before its first change and `Commit` (= `SetModel` + `Edited`) after, so one drag is one undo step; undo closes the drawing. The floating toolbar is self-painted inside the canvas (`TextRenderer` ignores the canvas's translate transform, so use `DrawString` there). Keys go to the canvas first (`DrawKeyDown`): Delete/Backspace only delete the selected item, never the whole drawing; Esc closes it.
- **Tools:** Select (move, 8 resize handles, rotate handle, Shift = keep aspect / 15° steps), Pen and Highlighter (Chaikin-smoothed on release), Eraser (whole items), shapes, Line/Arrow (snap to shapes), Text (typed in place, no caret movement), colour/fill/width menus, Front/Back/Delete, a bottom grip for the height.
- **Insert:** the Drawing button on the Notes toolbar, or `/` on an empty line (themed menu; the `/` is removed when something is picked).
- **Left out for now:** multi-select, copy/paste of items inside a drawing, labels inside shapes, image items.

**Notes kanban** (`src\Notes\Kanban\`, `src\Notes\Editor\DocView.Kanban.cs`), phase 3:
- **Format:** a `BlockKind.Kanban` atom block, its Markdown body in `Block.Data`, in a `konbini-kanban` fence: `## Column`, `- [ ] Title #label @yyyy-mm-dd` cards (`[x]` = done), indented lines = notes, indented `- [x]` lines = checklist. Labels are a fixed palette (`KanbanModel.Labels`). `KanbanModel.Parse` is tolerant (any bullet, `#`–`######` headings, tabs, blank lines, `#gray`; a bad date or unknown label stays in the title) and returns null for anything that isn't a board, which `MarkdownIO` then keeps as a Raw block (old JSON boards too). Unedited boards write back from `Source`.
- **Layout** (`KanbanLayout.Build`): equal-width columns (≥220 px scaled) that wrap onto more rows when narrow, plus an "Add column" tile as the last slot; rows stretch to the tallest column. Never scrolls sideways. When a note's only block is a board (`SoleBoard`), it uses the full page width.
- **Editing:** every change goes through `DocView.KanbanEdit` (Checkpoint, clone the model, change it, `SetBoard`, `Edited`), so one action is one undo step. Public helpers (`KanbanMoveCard`, `KanbanAddColumn`, …) are what the tests call. Drags: press on a card or column header, move 5 px, then a drop marker and ghost follow the mouse. Inline editors (add card, add column, rename) are a child `TextBox` kept over its slot by `KanbanSyncEditor`. Card details are in `KanbanCardDialog`. `DocView.KanbanConfirm` and `KanbanModel.TodayOverride` are the test switches.
- **Insert:** the Board toolbar button, `/` → Board, and the sidebar's "New board" (a note holding one board: To do / Doing / Done).
- **Left out for now:** multi-select, card colours beyond the label, drag-to-reorder from the keyboard.
- **Tests:** in `tests\notes.ps1` (`-shots <folder>` also saves wide and narrow boards and the card dialog, dark and light).

**Notes blocks and HTML export** (`src\Notes\Blocks\`, `src\Notes\Editor\DocView.Blocks.cs`, `src\Notes\HtmlExport.cs`), phase 4:
- **Format:** a `BlockKind.Html` atom: `<!-- konbini-block {json} -->`, the generated inline-styled HTML, `<!-- /konbini-block -->`. The JSON (`BlockData`: type + props, written on one line with `<>&` escaped so it can't close the comment) is the truth; `Block.HtmlText` is regenerated on edit (`Block.SetHtml`). Unedited blocks write back from `Source`. Corrupt JSON, an unknown type or a missing close marker leave a Raw block, so no text is lost. The HTML has no blank lines (Obsidian would end the HTML block there); newlines in text become `<br/>`.
- **One definition, two renderers:** each `BlockType` (`BlockTypes.All`: 15 types, schema `PropDef` text/multiline/colour/choice/number/bool/image/list, with defaults) builds an `RNode` tree. `BlockHtml.Generate` turns the tree into HTML; `BlockPaint` lays it out and paints it with GDI+/`TextRenderer` in the editor, so the two match. Grids/flows stack when narrow. Colours are translucent neutrals plus the note's accent, so one block works on light and dark pages.
- **Safety:** every user string goes through `BlockHtml.Esc`; `SafeHref` allows only http/https/mailto, `SafeImage` only vault-relative paths with an image extension and no `..` (checked again in the emitter and painter, not just on load). Don't build HTML any other way.
- **Editing:** clicking a block selects it (`SelectedHtmlIndex`); the workspace shows `BlockPane` (fields generated from the schema, rebuilt only when the JSON differs from what it shows). Typing in a field groups into one undo step (`UpdateHtml(…, "t:key")`); other changes are a step each. `BlockLibrary.ImportImage` copies the picked file into `assets\` under a unique name (25 MB cap). "Save as my block" writes `<vault>\.konbini\blocks\<name>.json`; the gallery (`BlockGallery`) and the `/` menu list them.
- **Moving blocks** (any kind): hover grip at the left (`MoveBlock`, drop marker) or Alt+Up/Down, one undo step. `MoveBlock` rewrites the blank lines on blocks written from `Source`, since the old last block has none. `MarkdownIO.Write` adds the blank line before an edited block that follows a verbatim last block.
- **Export** (`HtmlExport.Build`): one UTF-8 .html, well-formed XML, no external resources (images are data URIs, drawings inline SVG, kanban styled columns, wiki links plain text or a relative `.html`), with print CSS. Toolbar "Export ▾": Export HTML… (overwrite prompt) and Open in browser (a `Konbini-notes-<pid>` temp folder, removed on exit).
- **Left out for now:** per-block animation/custom CSS, nested blocks, rich text inside a block's text fields, image resizing.
- **Tests:** `tests\notes.ps1` (round-trip, escaping, unsafe links, image copy, move/undo, pane, My blocks, export; `-shots` also saves every block type, the properties pane and a narrow window, dark and light). In that script PowerShell variables are case-insensitive: don't name one `$md` or `$bd` next to `$MD`/`$BD`, and call `$BD::New` through `GetMethod('New')` (`::New` is read as a constructor).

**AI upscaler model:** `models\realesr-general-x4v3.onnx` is Real-ESRGAN (BSD-3), embedded into the exe by `build.ps1` and run through the in-box Windows ML (`Windows.AI.winmd`). It was generated once by `tools\export-model.py` in a throwaway Python virtual environment. The ONNX input is fixed at 464×464 (a 384-pixel tile plus a 40-pixel margin, wider than the model's 34-pixel receptive field so there are no seams). `TILE` in the script must match `Tile`/`Margin` in `src\Upscale\AiUpscaler.cs`.

**Background remover:** the user picks one of four models (`src\BgRemove\BgModels.cs`), each a dependency in `Registry`.

| Model | Dependency | Size | Provided as | Input and normalisation |
|---|---|---|---|---|
| Lite: U²-Net-P | `BgLite` | 4.6 MB | Embedded | 320², ImageNet mean and std |
| Standard: IS-Net | `BgFast` (fp16), plus `BgFull` (fp32) | 88 MB / 170 MB | Downloaded (fp16 from the user's own GitHub release, `Registry.StandardModelUrl`; fp32 from rembg) | 1024², `x/255−0.5` |
| High quality: BiRefNet-lite | `BgHq` | 214 MB | Downloaded | 1024², ImageNet, sigmoid on the output |
| Maximum quality: BiRefNet | `BgMax` | 928 MB | Downloaded | 1024², ImageNet, sigmoid on the output |

- **Default:** `BgModels.Recommended` picks Lite on PCs with under 6 GB of RAM or no graphics card, otherwise Standard. The user's choice is saved as `Settings.BgModel`.
- **Downloading:** every download, including models picked in the tool and Download in Settings → Components, first asks Yes/No (`DepPrompt.Ensure`), showing the size, source and licence. Nothing is fetched without a yes.
- **BiRefNet hardware limits:**
  - `UsesGpu` runs it on the GPU only with at least 8 GB (High) or 12 GB (Max) of dedicated video memory, read by `WinMl.DedicatedVideoMemory` from the registry.
  - A 4 GB RTX 3050 runs out of memory, or the driver resets (TDR), under DirectML. On the CPU it takes about 12 s and 7 GB of RAM for lite, or 21 s and 10 GB for full.
  - `CannotRunReason` blocks it below 12 or 16 GB of RAM.
  - `RunModel` falls back to the CPU if a GPU run fails.
- **Testing:** **don't run BiRefNet inference on the user's machine**, as they asked. `tests\bgremove.ps1` tests only Lite by default; `-models high,max` is opt-in. `tests\deps.ps1` checks only the download.
- **Shared pipeline:** after inference, every model goes through the same steps: min-max normalisation, guided-filter refinement, decontamination and `Compose`.
- **Memory:** `Memory.ReleaseAfterRun` (Core.cs) compacts the heap when a batch ends and unloads the AI models after 60 s idle (`RunStarting` cancels that). `NeedsFull` and the tool's status text must never load a model or hash a file on the UI thread: use `lastDev16` and `DepManager.LooksInstalled`. Downloaded models load with `LearningModel.LoadFromFilePath` while the `Acquire` handle is held; `WinMl.Run` copies outputs in one block through `IMemoryBufferByteAccess`.
- **Tensor names:** for non-Standard models they're read from `session.Model`. `WinMl.Run` binds the wanted output explicitly, because U²-Net has seven outputs.
- **Standard precision:** the half-precision copy was made by `tools\convert-fp16.py`. That script must keep `Resize` in full precision and use onnxruntime's converter. `BgPrecision` applies to Standard only: Automatic uses fp16 on a GPU and fp32 on a CPU; before fp16 is installed, `NeedsFull` decides from `WinMl.DedicatedVideoMemory`. Only the needed file is downloaded. The file to upload, its hash and the steps are in `hosting\README.md`.
- **Adding a model:**
  1. Download it and check that Windows ML loads *and runs* it on both GPU and CPU.
  2. Pin its hash in `Registry`.
  3. Add a `BgModel` entry with its input size, normalisation, sigmoid setting and hardware text.

`edge.ps1` answers message boxes from a timer, so tests can trigger dialogs. It temporarily denies write access on its own temp folders with `icacls` and restores it afterwards.

- There is no lint step and no project file. `build.ps1` calls the in-box compiler `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` directly. It references the .NET Framework assemblies, `System.Runtime(.WindowsRuntime).dll`, and the `.winmd` files in `C:\Windows\System32\WinMetadata`. To use a new assembly or WinRT namespace, add it there.
- The test scripts load `dist\Konbini.exe` in-process by reflection, so build first. To run one check, copy the relevant block into a scratch script, using the same `LoadFile` / `Find-C` / `Pump` pattern. Reach private members such as `AddPaths` through `BindingFlags.NonPublic`.
- `smoke.ps1` must stay saved as UTF-8 **with BOM**, because Windows PowerShell 5.1 needs it. It backs up the real settings file and restores it afterwards.
- `tests\make-video.cs` builds the sample MP4 that `convert.ps1` uses.

## Releases

Double-click `make-release.bat` (it runs `package.ps1`, then opens `dist\release`).

The version lives in `src\AppInfo.cs` (`AppInfo.Version`) and in `installer\Setup.cs`. They must match, and `package.ps1` checks this.

- **Installer** (`installer\Setup.cs`): a WinForms app that embeds gzipped copies of `Konbini.exe`, `Uninstall.exe` and `THIRD-PARTY-NOTICES.txt`. The same source compiled with `/define:UNINSTALLER` produces `Uninstall.exe`.
  - **Per user:** it installs to `%LOCALAPPDATA%\Programs\Konbini` with no admin rights, and refuses Program Files and Windows. It adds a Start menu shortcut, an optional desktop shortcut, and an HKCU Apps & features entry.
  - **Switches:** `/S` for silent, `/D=<dir>` to choose the folder, and `/KEEPDATA` to keep settings and downloads when uninstalling.
  - **Uninstall:** it relaunches itself from `%TEMP%`, waits for the original process to exit, and deletes only the files it installed, and only from the registered install folder.
- **Portable zip:** contains `Konbini.exe` plus a `Konbini.portable` marker file. With that marker present, `AppInfo.PortableDataDir` puts settings and dependencies in `Konbini Data\` next to the exe. If that folder isn't writable, it falls back to the user profile.
- **Icon:** `installer\konbini.ico` is generated by `tools\make-icon.ps1` and used by both the app and the installer.
- **Signing:** builds aren't code-signed, so Windows SmartScreen warns the first time someone runs them.

## Language and API constraints

- **C# 5 only.** The in-box csc doesn't support `$""` strings, `?.`, `nameof`, expression-bodied members or `out var`.
- **WinRT async: never use `AsTask()`.** It needs the SDK-only `Windows.winmd`. Use the `WinRT.Await(...)` helpers (they block on the operation's `Completed` event) in `src/Convert/WinRT.cs`, plus `WinRT.Open`, `WinRT.Create`, `WinRT.ReadAll` and `WinRT.FromBytes`.
- File formats are hand-written; there are no libraries for them:
  - PDF writer: `PdfWriter.cs`
  - OpenXML docx/xlsx: `Documents.cs`, `Data.cs`
  - tar: `Archives.cs`
  - RTF: `Documents.cs`
  - JSON uses `JavaScriptSerializer`, and `Json.Parse` normalizes `object[]` to `ArrayList`.
  - Audio/video, PDF rendering, and WebP/HEIC decoding use Windows' own `MediaTranscoder`, `Windows.Data.Pdf` and `BitmapDecoder`. They depend on the codecs present on the machine, so report a missing codec with a clear message.

## Architecture

- **Shell:** `src/Program.cs`. `MainForm` has a sidebar (search box, owner-drawn nav `ListBox` grouped by `ITool.Category`, Settings button) and a content panel. Each page is built once with `Page(title, desc, body)`, cached in `views`, and recoloured in place when the theme changes. The page's `TableLayoutPanel` columns must use `Percent`, never the default AutoSize, so content can't push the page wider than the window.
- **Home page** (`src/Home.cs`): the startup page, and the first sidebar item. `HomeTool` is an `ITool`, so the busy guard, clear-on-leave and flicker-free switching all apply to it.
  - `HomeSuggest.Analyse` expands folders (up to 10,000 files) and classifies each file off the UI thread. It uses the same rules the tools' batches use: `ImageUtil.IsImage` for the image tools, `FileDetector` category Video for Video Compressor, and `Converters.TargetsFor` for File Converter.
  - **Simple tools run right on Home.** These are the ones with a `Quick` verb in `HomeSuggest.Info` (Compress, Upscale, Cut out).
    - `HomeView.RunQuick` borrows the tool's own `BatchImagePanel` through `MainForm.PanelFor`, which builds the page off-screen.
    - It uses the panel's `AddFiles`, `StartRun`, `RunProgress`, `RunCompleted`, `StopRun` and `LastOutputs`, so the tool's real processing and current settings are used.
    - Output goes next to the originals, using the tool's suffix.
    - The batch is cleared afterwards. `HomeView.Busy` blocks switching pages while it runs.
  - **Tools with real choices** (Resizer, Video Compressor, File Converter) show "Open tool". Every quick card also has a "More options" link. Both call `MainForm.OpenToolWith`, which opens the tool and passes the files to `AddFiles`.
  - **When adding a tool,** give it a reason and an order in `HomeSuggest.Info`, and a classification rule in `Analyse`.
  - Tested by `tests\home.ps1`.
- **Adding a tool:** implement `ITool` (`Name`, `Category`, `Description`, `CreateView()`), then register it in `ToolRegistry.All()` in `src/Core.cs`.
- **`BatchImagePanel`** (`src/Core.cs`) is the shared batch UI that every tool reuses. It provides:
  - a toolbar for add, add folder, remove and clear
  - a ListView that switches between list and thumbnail views, with up to 3 background thumbnail workers. Thumbnails are decoded by Windows Imaging at thumbnail size (`ImageUtil.WicThumb`), because GDI+ decoding holds a process-wide lock that freezes the UI's painting; GDI+ is only the fallback. Results are applied in batches (`FlushThumbs`), and image-list slots are reserved by doubling (`AddThumbImages`), because `ImageList.Images.Add` is O(n²) for big lists
  - Options and Output cards
  - a progress bar, and a run button that processes files in parallel (`Parallel.ForEach`, at most 4 workers)

  Tools customise it through these hooks:

  | Hook | What it does |
  |---|---|
  | `Accept` | Filters which files are accepted |
  | `Describe` | Fills column 2 |
  | `Noun`, `Suffix`, `WarnOnEmptySuffix` | Set wording and the output suffix |
  | `ItemsChanged` | Fires when the file list changes |
  | `UniformSize`, `SizesPending` | Report image sizes |
  | `BeforeRun` | Runs on the UI thread before processing; copy UI values into locals here, because workers must not touch controls |
  | `Process(src, baseOut) -> status string` | Converts one file |
  | `ReservePath(path)` | Returns a unique output path; always use it, and never overwrite the source |
  | `AutoSuffix` | Builds a suffix that describes the settings, e.g. `_upscaled-4x`, `_compressed-q75`, `_resized-fit-1920x1080`. Changing any option control refreshes it (`HookOptionChanges`). Typing in the box makes the suffix custom, and "Use automatic" switches back. Call `RefreshSuffix()` for changes the hook can't see, such as a colour picker |
| `Thumbnail`, `MaxWorkers`, `DetailsHeader` | Custom thumbnail (video frames), parallelism limit (video uses 1), and the column-2 header |

- **Converter pipeline** (`src/Convert/`):
  1. `FileDetector.Detect` identifies each file by its **content**, not its extension, and returns a `FileKind`.
  2. `Converters.TargetsFor(kind)` lists the formats that kind can become.
  3. `Converters.Convert(...)` sends the file to the matching handler: `ImageConv`, `PdfConv`, `MediaConv`, `DocReaders`/`DocWriters` (through the shared `Doc` model), `Tables`, `Subtitles` or `Archives`.

  To add a format, add detection in `FileKind.cs`, targets in `TargetsFor` and `ExtensionFor`, and a handler, then add a check to `tests\convert.ps1`.
- **Turning tools off** (Settings → Tools): `Settings.DisabledTools` (tool names, saved as `disabledTools=a|b`), checked by `Settings.IsEnabled` (Home is always on). Tools in `Settings.DefaultOff` (Free Games) start off; turning one on saves it in `EnabledTools` (`enabledTools=`). Always change state through `Settings.SetEnabled`. Turned-off tools are left out of the sidebar and `HomeTool.Tools`, `ShowTool`/`PanelFor`/`OpenToolWith` refuse them, and `MainForm.ApplyToolSettings` disposes a built page (unless it's busy) and compacts memory. Tested in `smoke.ps1`.
- **Sidebar colours:** `MainForm.CategoryColour` gives each category one soft colour (Audio amber, Files slate, Images green, Other sky, PDF red, Video violet; Favourites gold), used only for the group's dot and header tint and the selected tool's bar. A faint `SidebarSel` line divides the groups; headers are taller rows (`HeaderRow`, via `OwnerDrawVariable` + `MeasureItem`) so the divider has space above and the heading sits just over its tools. The sidebar is dark in both themes, so the colours are picked for a dark background. A new category falls back to `Theme.Accent` until it gets a colour.
- **Favourites** (sidebar): `Settings.FavoriteTools` (names in the user's order, saved as `favoriteTools=a|b`). `Populate` puts them in a `★  FAVOURITES` group after Home and leaves them out of their category, so each tool is listed once (the nav holds `ITool` objects, so a duplicate would confuse selection). `MainForm.HookFavorites`: right-click menu (`Theme.Menu()`, a themed `ContextMenuStrip` with an accent tick for checked items) to add/remove/move, Alt+Up/Down on the selected favourite, and drag to reorder (`DoDragDrop`, so the list doesn't switch pages mid-drag; `FavSlot` maps the drop point to the saved list, `dropLine` draws the marker). Tested in `smoke.ps1`.
- **Theming** (`src/Theme.cs`, `src/Settings.cs`):
  - `Theme.Apply(control)` walks the control tree and colours each control by its type and its `Tag` marker (`primary`, `muted`, `sidebar`, `toggle-on`, `toggle-off`). After building controls dynamically, call `Theme.Apply` on their container.
  - Every auto-scrolling panel gets the dark scrollbar from `Theme.Apply` (`ScrollbarTheme`, re-applied on handle creation, colour change and resize), so new pages don't need their own `NativeTheme` call.
  - Dark mode also uses `SetWindowTheme` (`DarkMode_ItemsView`, `DarkMode_CFD`) and the DWM title-bar attributes.
  - Settings (theme mode and default batch view) are saved to a file. `Settings.Save()` calls `Theme.Refresh()` and raises `Changed`.
- **Custom controls:**
  - `NumBox` replaces `NumericUpDown`, which can't be themed dark. Its base constructor runs before `Inner` exists, so keep the null guards.
  - `Card`: a rounded panel with a small heading.
  - `SlimProgress`: a thin progress bar.
  - Check boxes and radio buttons: `Theme.Apply` makes them flat and `HookGlyph` paints the box itself (accent fill and a white tick or dot when on, an outline when off), because the flat glyph barely shows in dark mode. It only draws for `CheckAlign = MiddleLeft`.
- **Drop-downs:** always `new FlatCombo { ... }`, never a plain `ComboBox`. It paints its closed box itself (double-buffered, so no hover flicker) and its open list in theme colours, and keeps its natural height; never clip an input to fit a row.
- **Text boxes:** `Theme.Apply` gives every `TextBox` Ctrl+Backspace / Ctrl+Delete word deletion (`Ui.WordDelete`). `Ui.Cue` sets placeholder text.

## Windows desktop requirements (from the user)

- Support DPI scaling at 100%, 125%, 150% and 200%, and resizing, maximizing and restoring the window, with **no clipping and no horizontal scrolling**. ListView columns refit in `FitColumns()` whenever the list or the window size changes.
- Keep the UI responsive. Do heavy work off the UI thread and marshal updates back with `BeginInvoke`.
- Dispose bitmaps, streams and WinRT objects promptly. Clean up temporary files, and leave no background work running after the app closes.
- Files and paths:
  - Handle Unicode names, names with spaces, locked files, read-only folders and low disk space, with clear error messages.
  - Never overwrite or delete user files without the user confirming.
  - Never execute input files.
  - Don't require administrator rights.

## External dependencies (from the user)

`src\Deps\` is the central dependency manager, and every external dependency must go through it.

| File | What it does |
|---|---|
| `Dependency.cs` | `Registry`: every dependency, with its source (embedded or downloaded), a hard-coded HTTPS URL, size, SHA-256 of both the download and the installed file, and for a ZIP the single entry to extract. It also holds the allowed hosts. |
| `DepManager.cs` | `Status`, `EnsureInstalled`, `InstallFromFile`, `Uninstall`, `Acquire`, `OpenEmbedded`, `SafeEntryPath`, and `RootOverride` as the test switch. |
| `DepPrompt.cs` | `Ensure(owner, dep)`: asks the user, shows the size, source and licence, then runs a cancellable progress dialog. `AutoAnswer` is the test switch. |

- **Small dependencies are embedded:** the upscaler model and the Lite background model. Large ones (ffmpeg, the full background model) are downloaded to `%LOCALAPPDATA%\Konbini\deps\<id>\` when a tool first needs them. A tool calls `DepPrompt.Ensure` in `BeforeRun`.
- **Settings → Components** lists every dependency and its status, with Download, Remove, Repair and From file… buttons. Status is computed off the UI thread.
- **Adding a dependency:** add a `Registry` entry with pinned hashes, measured from a file you downloaded and checked yourself. Embed it in `build.ps1` only if it's small. Call `DepPrompt.Ensure` before using it, then get it from `DepManager.Acquire` or `OpenEmbedded`.

Rules. All of these are enforced in code and covered by `tests\deps.ps1`, which uses a temp root; add `-offline` to skip the real download.
- **Detection:** "installed" means Konbini's own copy exists and its SHA-256 matches. The hash also pins the version.
  - Copies on `PATH` or anywhere else are never used.
  - A verified copy is never downloaded again or overwritten. Only a damaged copy is replaced, using `File.Replace`.
- **Downloads:**
  - HTTPS only, with TLS 1.2 forced, from fixed `Registry` URLs only. Both the start URL and the final URL after redirects must be on `Registry.AllowedHosts`.
  - URLs never come from the UI, files or servers.
  - Free disk space is checked first.
  - Data goes to `download.partial`, which is resumed with a `Range` request after an interruption or cancel.
  - The download is hash-checked before extraction, and the extracted file is checked again before it's moved into place. Nothing is executed before both checks pass.
- **Archives:** only the single named entry is extracted, to a fixed file name, and its size is checked. `SafeEntryPath` rejects `..`, absolute paths and drive letters. Never use `ExtractToDirectory`.
- **Concurrency:** an in-process lock plus a named `Mutex` (`Local\Konbini-dep-<id>`). Whoever acquires second re-checks the status and does nothing if the install already happened.
- **Cleanup:** temp files go in `finally`. Stale `*.tmp` files from a crash are deleted on the next attempt, but `download.partial` is kept so it can resume.
- **Using a dependency:** `Acquire` opens the file with `FileShare.Read` and verifies it while holding that handle. Keep the handle open while the dependency is in use, so the file can't be swapped or deleted.
- **Permissions:** per-user folder only. No admin rights, registry or PATH changes.
- **Errors:** `DependencyException` carries a friendly message, and `NeedsInstall` is set when a download would fix it.
- **Licensing:** ffmpeg is GPL. Because it's downloaded from its official release rather than shipped inside Konbini, it isn't part of the Konbini binary.

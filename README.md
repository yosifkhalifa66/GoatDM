# GoatDM 1.0

GoatDM is a lightweight Windows download manager for user-authorized direct
media/file URLs and public YouTube video and playlist pages. Version 1.0 provides a persistent
download queue, batch link import, resumable transfers where supported,
source-reported video/audio format choices, and a per-user installer.

## GoatDM 1.0

- Add direct HTTP/HTTPS video, audio, and file URLs; paste a YouTube video
  page to inspect its available resolutions, frame rates, and audio bitrates,
  audio languages, and captions, or choose an audio-only download. Playlist
  links open a review screen where you can select videos and apply a saved
  quality preset. Saved media profiles can specify output container, preferred
  audio language, subtitle languages, automatic captions, and skip-existing.
  Import multiple direct links.
- Opt in to checking a public playlist every 1, 6, 12, or 24 hours while GoatDM
  is open. Newly discovered videos are deduplicated and queued with the saved
  preset; subscriptions can be paused or removed.
- Add Metalink `.meta4`/`.metalink` documents. GoatDM validates HTTP(S) mirrors,
  falls back when a mirror fails, and verifies SHA-256 when provided.
- Scan a user-supplied public HTML page for common file links, review the
  matches, and add selected items. GoatDM does not crawl the site automatically.
- Parallelize direct downloads with configurable byte-range connections when
  the server supports ranges; otherwise use a normal single connection.
- Choose a save folder, monitor progress and transferred size, start/pause/
  resume/retry downloads, open completed files, and remove queue entries.
- Filter by file category, sort by date/name/size, search download history, and
  import/export unfinished queue entries as JSON. Imported entries are paused
  and use the current destination folder.
- Save named media-quality presets, choose the default preset, and limit the
  queue to one, two, or three concurrent downloads.
- Turn on Smart Mode to apply the selected default media preset to detected
  YouTube videos without opening the format dialog. Playlist links are
  auto-detected and still open for review before batch items are queued.
- Schedule queued downloads for a future time. Scheduled jobs persist and start
  when GoatDM is running; GoatDM must be open at the scheduled time.
- Optionally register a `goatdm:` link handler during setup and load the
  included Chrome/Edge extension. It sends only the active page and only after
  you explicitly click **Send page to GoatDM**; right-clicking a link offers
  **Download link with GoatDM**. It does not monitor browsing.
- Display a per-item percentage when the source reports a total size, or an
  animated activity indicator with bytes received when the total is unknown.
  Media downloads also use yt-dlp's live percentage when available, including
  progress output that reports a percent without byte totals.
- Bundle yt-dlp, Deno, and FFmpeg with both the portable release and installer.
  The release build verifies each official upstream checksum; setup installs
  the tools beside GoatDM, so YouTube downloads need no separate first-run
  download. License notices, FFmpeg build provenance, and its matching source
  archive are included under `licenses\`.
- Keep download history and preferences across restarts. Partial files are
  retained to resume when the server supports HTTP byte ranges.
- Install per Windows user with a Start Menu shortcut and normal Windows
  uninstall registration; admin rights are not required.
- Build the Windows x64 portable app and installer with `.\Publish.ps1`. The
  resulting artifacts are in `release\`.
- Run the focused transfer checks with
  `dotnet run --project tests\GoatDM.SmokeTests.csproj --configuration Release`.

**Scope:** Media support is limited to public YouTube video and playlist links
that expose formats through yt-dlp, plus direct HTTP/HTTPS links. Playlists are
reviewed before items enter the queue; each item uses the selected preset's
source-available quality caps. Audio-language and available subtitle/caption
choices are supported for individual videos and saved batch presets. Playlist
subscriptions are opt-in and run only while GoatDM is open; channel
subscriptions, other streaming sites, transcoding, and automatic browser
interception are not supported. GoatDM does not sign in, bypass DRM, or defeat access controls.
Only download media you own or are authorized to save, and follow the source
site's terms. The feature inventory below also describes future product ideas,
not all shipped features.

## Product direction

- **Simple by default:** paste a URL or use an explicit browser action to add a
  download; advanced controls stay out of the way until needed.
- **Reliable first:** resumable transfers, visible errors, safe retries, and
  predictable queue behavior matter more than headline speed claims.
- **Permission-aware:** support sources and workflows the user is authorized to
  access. Do not bypass DRM, paywalls, authentication, or a site's access
  controls. Site support depends on that site's terms and available interfaces.
- **Lean:** keep the background process idle when not in use, avoid bundled
  adware, and make browser integration optional and user-controlled.

## Feature inventory

### Media downloads (shipped and planned)

- Video and audio from supported, permitted sources.
- Choose from formats and quality levels actually offered by the source;
  include resolution, frame rate, codec, audio language, and file size where
  available.
- Audio-only downloads from available source formats; conversion and advanced
  container/codec choices.
- **Shipped:** select available subtitle/caption languages for a video,
  including auto-generated captions where the source exposes them.
- **Shipped:** YouTube playlist entry discovery/review and selected-video
  batches with a chosen quality preset.
- Channel and collection downloads from other sources.
- Per-item and batch progress, pause/resume/cancel, retry, and clear failure
  explanations.
- Reusable named quality presets with a selectable default.
- **Shipped:** opt-in Smart Mode applies the saved preset to recognized videos;
  supported video and playlist links are auto-classified before download.

### General download manager (planned)

- **Shipped:** HTTP(S) Metalink mirror selection and SHA-256 integrity checks.
- Future: FTP/SFTP adapters, after protocol-specific credential and host-key UX.
- **Shipped:** per-download HTTP byte-range segmentation with configurable
  connection count, safe range-state resume, and fallback when a server does
  not support byte ranges.
- Queueing, priorities, per-download bandwidth limits, and pause/resume when
  the server supports it.
- Retry/backoff for transient failures, disk-space checks, checksum support
  when a source provides one, and duplicate handling.
- **Shipped:** automatic file categories, category filtering, sorting by
  added date/name/received size, and queue backup import/export.
- Tags, filename rules, category-specific destinations, and file-type rules.
- Drag-and-drop URLs/files, clipboard prompt (opt-in), and batch URL import.
- Scheduling, queued batches, and optional post-download actions.
- Download history, search/filter/sort, and import/export of queue settings.

### Browser-assisted capture

- **Shipped:** optional Chrome/Edge extension with explicit **Send page to
  GoatDM** and right-click **Download link with GoatDM** actions, installed
  manually from the provided extension folder.
- The extension reads the current tab only after the popup is opened and
  hands off only after the explicit button click; it does not inspect page
  content, run content scripts, or intercept downloads.
- **Future:** user-controlled capture rules by site/file type, allowlists,
  blocklists, and a global pause switch. The current extension uses a
  per-user `goatdm:` protocol handler rather than native messaging.
- No silent collection of browsing history, hidden capture, or attempts to
  defeat a site's protections. Some streaming services do not expose a
  downloadable media URL and will not be supported.

### Experience and maintenance

- Light/dark/system theme, accessible contrast, keyboard navigation, and
  resizable layout.
- Notifications, tray controls, startup preference, and sensible defaults.
- Localization-ready UI, privacy-respecting diagnostics, signed updates, and
  configurable retention of download history.

## Recommended UI

Use a focused desktop layout:

1. **Sidebar:** Downloads, Queue, Media, Scheduled, History, and Settings.
2. **Top action area:** prominent URL field, Paste, Add, and optional browser
   connection indicator.
3. **Download list:** compact rows with filename, source, status, progress,
   speed, ETA, size, and per-item pause/cancel/retry actions.
4. **Details drawer:** format/quality, destination, subtitles, and advanced
   options only for the selected item.
5. **Batch review:** editable list of detected items before a playlist or
   imported batch begins.

Prefer a restrained dark/light neutral palette, one accent color, clear status
colors, subtle motion, and skeleton/progress states rather than a dashboard
crowded with charts. Keep motion short and respect reduced-motion settings.

### GoatDM 1.0 visual direction

The WinForms prototype has been replaced with a custom WPF shell: warm paper
surfaces, a deep pine navigation rail, leaf-green actions, a restrained mint
highlight, typographic hierarchy, and hand-drawn vector line icons. Queue rows
show file type, source, progress, size/speed, state, and the action valid for
that state. The entrance motion is brief and disabled when Windows has
client-area animations turned off.

The reference research informed the hierarchy and interaction model, not a
pixel-for-pixel copy: [Motrix's UI and project](https://motrix.app/) /
[source](https://github.com/agalwood/Motrix) emphasize an overview, one visible
task list, progress, speed, pause/retry, and settings; [Free Download
Manager](https://www.freedownloadmanager.org/) emphasizes resumable jobs and
browser handoff; [4K Video Downloader Plus](https://www.4kdownload.com/products/videodownloader-42)
demonstrates paste-first media workflows, source-available resolution/audio
choices, subtitles, and batch management; and
[IDM](https://www.internetdownloadmanager.com/features2.html) highlights
categories, queues, and interface customization. The shell follows Microsoft's
[Windows design guidance](https://learn.microsoft.com/en-us/windows/apps/design/)
for clear navigation, typography, iconography, responsive layout, and
accessible motion.

## Development plan

### Phase 0 — validate and scope

- Choose the Windows UI/runtime and download engine after a small technical
  spike; confirm licensing, supported sources, and packaging requirements.
- Define source permissions, privacy behavior, and error/unsupported-source UX.
- Agree on MVP boundaries before promising broad site compatibility.

### Phase 1 — reliable file and YouTube downloads (GoatDM 1.0)

- Implemented the Windows app shell, URL-add flow, batch import, queue,
  progress, pause/resume, retry, destination selection, persisted history, and
  a per-user installer.
- Supports direct HTTP/HTTPS downloads with resumable, parallel byte ranges
  where available, and YouTube video/playlist downloads. Video options use
  source-derived resolution, frame-rate, audio-language, and audio-quality
  selection, plus subtitles/captions and audio-only downloads. Playlists are
  reviewed before queueing.
- Added page-link extraction with a selection review, category/status/search
  filters, sorting, queue JSON backups, and queue concurrency/scheduling controls.
- yt-dlp, Deno, and FFmpeg are bundled in the installer and portable package
  after upstream SHA-256 verification. GPLv3 text, third-party notices, FFmpeg
  build provenance, and the matching FFmpeg source archive are included.
- Focused smoke tests cover direct file downloads, HTTP range resume, and
  explicit rejection of webpages, unsupported protocols, and incomplete
  transfers, plus parsing available media formats.

### Phase 2 — browser integration

- Implemented optional, explicit page handoff through a per-user `goatdm:`
  protocol registration and a Chrome/Edge extension that the user loads
  manually. No native-messaging host or background capture is installed.

### Phase 3 — additional media sources (future)

- Add a source-adapter boundary and integrate only sources with permitted,
  maintainable access methods.
- Add other supported sources, channels, subtitles, and additional batch
  workflows.
- Test source changes and communicate unsupported/private/protected cases
  clearly rather than silently failing.

### Phase 4 — power features and polish (partially implemented)

- Added saved quality presets, queue concurrency limits, schedule controls,
  playlist review, optional browser handoff, and per-download speed caps.
  Priorities, accessibility/localization work, signing, and updates remain
  future improvements.
- Profile startup, idle memory, and large queues; keep optional features out of
  the core path.

## Initial MVP success criteria

- A user can add a permitted direct file URL or a YouTube video page, choose
  available media formats, monitor progress, and find the completed file.
- Queue and history remain consistent through app restart.
- Browser handoff is optional, transparent, and user-initiated.
- Unsupported sources and blocked/resume-unsupported cases explain what
  happened without claiming success.

## Reference research

- [4K Video Downloader Plus](https://www.4kdownload.com/products/videodownloader-42)
  — media quality/format choices, playlists/channels, subtitles, Smart Mode,
  browser, batch management, history import/export, and subscriptions. Its
  [playlist guide](https://www.4kdownload.com/howto/howto-download-youtube-playlist/13)
  documents a review/quality/folder step before starting the batch, while its
  [subtitle guide](https://www.4kdownload.com/howto/howto-download-youtube-subtitles/3)
  shows language selection before download.
- [yt-dlp](https://github.com/yt-dlp/yt-dlp) — media metadata/format discovery
  and downloads; [Deno](https://deno.com/) provides yt-dlp's YouTube JavaScript
  runtime; [FFmpeg](https://ffmpeg.org/) merges separate video/audio streams.
  These tools are obtained from their upstream releases only after user
  confirmation and checksum verification.
- [Internet Download Manager features](https://www.internetdownloadmanager.com/features2.html)
  — browser integration, queues/scheduling, resume/retry, categories,
  segmentation, link grabbing, limits, and interface customization.
- [IDM dynamic segmentation](https://www.internetdownloadmanager.com/support/segmentation.html)
  — server-aware range splitting, connection reuse, and persisting segment
  positions to resume interrupted transfers.

These are feature references, not promises of compatibility or endorsement.

## Repository layout

- `src\GoatDM\` — WPF application and its icon/assets.
- `installer\` — per-user Windows setup project.
- `tests\` — focused transfer and format smoke tests.
- `release\` — portable app, installer, and release notes.
- `Publish.ps1` — builds both release executables.

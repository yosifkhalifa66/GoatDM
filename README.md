# GoatDM

GoatDM is a lightweight download manager for Windows. Manage direct file downloads and authorized YouTube video or playlist downloads from one queue, with clear progress, quality controls, and optional browser handoff.

## Download GoatDM 1.0.0

- [Windows installer](https://github.com/yosifkhalifa66/GoatDM/releases/download/v1.0.0/GoatDM-Setup.exe) - installs for the current Windows user; administrator access is not required.
- [Portable ZIP](https://github.com/yosifkhalifa66/GoatDM/releases/download/v1.0.0/GoatDM-Portable.zip) - extract and run `GoatDM.exe`.
- [All release files and checksums](https://github.com/yosifkhalifa66/GoatDM/releases/tag/v1.0.0)

The installer is currently unsigned, so Windows SmartScreen may show a warning. The installer adds a Start Menu shortcut and an uninstall entry. Download history and preferences are kept when GoatDM is uninstalled.

## Features

### Video and audio

- Add supported public YouTube video URLs, inspect formats offered by the source, and choose video resolution, frame rate, audio quality, or audio-only output.
- Select available audio languages and subtitles/captions, including automatic captions when provided by the source.
- Review playlist entries and select which videos to queue.
- Enable **Smart Mode** to apply your default saved quality preset to detected videos. Playlists are still shown for review before queueing.
- Save named media presets with preferred quality, container, language, subtitle, and skip-existing options.
- Subscribe to public playlists and check for new entries at a chosen interval while GoatDM is running.

### Files and queue

- Download direct HTTP/HTTPS file and media URLs, import multiple links, or scan a user-supplied public page for common file links to review.
- Add Metalink `.meta4`/`.metalink` files. GoatDM can try HTTP(S) mirrors and verify SHA-256 hashes when supplied.
- Pause, resume, retry, and monitor downloads. Progress uses a percentage when the source provides one; otherwise GoatDM shows available byte and activity information.
- Resume partial direct downloads when the server supports byte ranges. Parallel range connections are used when supported, with a single-connection fallback.
- Organize queue items by category and status; search and sort downloads; set concurrency and per-download speed limits; and schedule queued downloads.
- Export and import queue backups as JSON. Scheduled jobs and playlist subscriptions run only while GoatDM is open.

### Optional browser handoff

The included Chrome/Edge extension provides **Send page to GoatDM** and a right-click **Download link with GoatDM** action. Install it manually from `browser-extension\` after enabling the optional `goatdm:` protocol handler in setup. The extension acts only after you explicitly choose an action; it does not monitor pages, collect browsing history, or intercept downloads.

## Bundled tools

The installer and portable release include **yt-dlp**, **Deno**, and **FFmpeg**, so supported media downloads do not require a separate first-run tool download. The release build verifies upstream checksums. Third-party notices, license texts, FFmpeg build details, and the matching FFmpeg source archive are included in the distribution.

## Requirements and limitations

- Windows x64.
- Media extraction is currently for supported public YouTube video and playlist URLs; direct downloads support HTTP/HTTPS URLs. Available formats and progress depend on the source.
- FTP/SFTP, channel subscriptions, other streaming sites, DRM bypass, and automatic browser interception are not supported.
- GoatDM does not sign in or bypass access controls. Download only content you own or are authorized to save, and follow the source site's terms.

## Build and test

Install the .NET 10 SDK on Windows, then run these commands from the repository root:

```powershell
dotnet run --project tests\GoatDM.SmokeTests.csproj --configuration Release
.\Publish.ps1
```

`Publish.ps1` builds the Windows x64 app and installer, stages the browser extension and media tools, and writes release artifacts to `release\`. It downloads the media tools from their upstream sources and verifies their checksums.

## Repository layout

- `src\GoatDM\` - WPF desktop application.
- `installer\` - per-user Windows installer.
- `browser-extension\` - optional Chrome/Edge handoff extension.
- `tests\` - focused smoke tests.
- `Publish.ps1` - release build and packaging script.

Preferences and queue history are stored under `%LOCALAPPDATA%\GoatDM`. Completed downloads are saved to the destination selected in the app.

## License

GoatDM is licensed under the MIT License; see [LICENSE](LICENSE). Bundled third-party tools and materials remain subject to their own licenses, included in the distribution.

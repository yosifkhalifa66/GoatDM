param(
    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$releaseDirectory = Join-Path $root 'release'
$publishDirectory = Join-Path $root 'bin\publish-app'
$setupPublishDirectory = Join-Path $root 'bin\publish-setup'
$toolDirectory = Join-Path $releaseDirectory 'tools'
$licenseDirectory = Join-Path $releaseDirectory 'licenses'

function Get-WebText {
    param([string]$Uri, [hashtable]$Headers)

    $response = Invoke-WebRequest -Uri $Uri -Headers $Headers -UseBasicParsing
    if ($response.Content -is [byte[]]) {
        return [System.Text.Encoding]::UTF8.GetString($response.Content)
    }
    return [string]$response.Content
}

New-Item -ItemType Directory -Path $releaseDirectory -Force | Out-Null
foreach ($obsoleteFile in @('GoatDM-Setup.sed', 'Install.ps1', 'Uninstall-GoatDM.ps1')) {
    $obsoletePath = Join-Path $releaseDirectory $obsoleteFile
    if (Test-Path -LiteralPath $obsoletePath -PathType Leaf) {
        Remove-Item -LiteralPath $obsoletePath -Force
    }
}

dotnet publish (Join-Path $root 'src\GoatDM\GoatDM.csproj') `
    --configuration Release `
    --runtime $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    --output $publishDirectory
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$application = Join-Path $publishDirectory 'GoatDM.exe'
if (-not (Test-Path -LiteralPath $application -PathType Leaf)) {
    throw "Published application was not found: $application"
}
Copy-Item -LiteralPath $application -Destination (Join-Path $releaseDirectory 'GoatDM.exe') -Force
$extensionDirectory = Join-Path $releaseDirectory 'browser-extension'
New-Item -ItemType Directory -Path $extensionDirectory -Force | Out-Null
Copy-Item -Path (Join-Path $root 'browser-extension\*') -Destination $extensionDirectory -Recurse -Force

$headers = @{
    'User-Agent' = 'GoatDM-ReleaseBuilder/1.0'
    Accept = 'application/vnd.github+json'
}
$mediaStage = Join-Path (Join-Path $root 'bin') ('media-tools-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $mediaStage -Force | Out-Null
$ffmpegExtractDirectory = Join-Path $mediaStage 'ffmpeg'
New-Item -ItemType Directory -Path $ffmpegExtractDirectory -Force | Out-Null
try {
    $ytDlpRelease = Invoke-RestMethod -Uri 'https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest' -Headers $headers
    $ytDlpAsset = $ytDlpRelease.assets | Where-Object { $_.name -eq 'yt-dlp.exe' } | Select-Object -First 1
    $ytDlpChecksumsAsset = $ytDlpRelease.assets | Where-Object { $_.name -eq 'SHA2-256SUMS' } | Select-Object -First 1
    if ($null -eq $ytDlpAsset -or $null -eq $ytDlpChecksumsAsset) {
        throw 'The latest yt-dlp release did not contain its Windows executable and checksum list.'
    }
    $ytDlpChecksums = Get-WebText -Uri $ytDlpChecksumsAsset.browser_download_url -Headers $headers
    $ytDlpChecksumLine = $ytDlpChecksums -split "`r?`n" |
        Where-Object { $_ -match '^\s*[0-9a-fA-F]{64}\s+\*?yt-dlp\.exe\s*$' } |
        Select-Object -First 1
    if (-not $ytDlpChecksumLine) {
        throw 'The official yt-dlp checksum list did not contain yt-dlp.exe.'
    }
    $ytDlpHash = [regex]::Match($ytDlpChecksumLine, '[0-9a-fA-F]{64}').Value
    $ytDlpPath = Join-Path $mediaStage 'yt-dlp.exe'
    Invoke-WebRequest -Uri $ytDlpAsset.browser_download_url -OutFile $ytDlpPath -Headers $headers -UseBasicParsing
    if ((Get-FileHash -LiteralPath $ytDlpPath -Algorithm SHA256).Hash -ne $ytDlpHash.ToUpperInvariant()) {
        throw 'The downloaded yt-dlp executable failed official SHA-256 verification.'
    }

    $denoRelease = Invoke-RestMethod -Uri 'https://api.github.com/repos/denoland/deno/releases/latest' -Headers $headers
    $denoAsset = $denoRelease.assets | Where-Object { $_.name -eq 'deno-x86_64-pc-windows-msvc.zip' } | Select-Object -First 1
    $denoChecksumAsset = $denoRelease.assets | Where-Object { $_.name -eq 'deno-x86_64-pc-windows-msvc.zip.sha256sum' } | Select-Object -First 1
    if ($null -eq $denoAsset -or $null -eq $denoChecksumAsset) {
        throw 'The latest Deno release did not contain the expected Windows archive and checksum.'
    }
    $denoChecksumText = Get-WebText -Uri $denoChecksumAsset.browser_download_url -Headers $headers
    $denoHash = [regex]::Match($denoChecksumText, '[0-9a-fA-F]{64}').Value
    if (-not $denoHash) {
        throw 'The official Deno checksum file did not contain a SHA-256 hash.'
    }
    $denoArchive = Join-Path $mediaStage 'deno.zip'
    Invoke-WebRequest -Uri $denoAsset.browser_download_url -OutFile $denoArchive -Headers $headers -UseBasicParsing
    if ((Get-FileHash -LiteralPath $denoArchive -Algorithm SHA256).Hash -ne $denoHash.ToUpperInvariant()) {
        throw 'The downloaded Deno archive failed official SHA-256 verification.'
    }
    Expand-Archive -LiteralPath $denoArchive -DestinationPath $mediaStage -Force
    $denoPath = Join-Path $mediaStage 'deno.exe'
    if (-not (Test-Path -LiteralPath $denoPath -PathType Leaf)) {
        throw 'The verified Deno archive did not contain deno.exe.'
    }

    $ffmpegVersion = (Get-WebText -Uri 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip.ver' -Headers $headers).Trim()
    if ($ffmpegVersion -notmatch '^[0-9][0-9A-Za-z._-]*$') {
        throw "The FFmpeg release version was invalid: $ffmpegVersion"
    }
    $ffmpegArchiveUrl = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
    $ffmpegChecksumText = Get-WebText -Uri ($ffmpegArchiveUrl + '.sha256') -Headers $headers
    $ffmpegHash = [regex]::Match($ffmpegChecksumText, '[0-9a-fA-F]{64}').Value
    if (-not $ffmpegHash) {
        throw 'The official FFmpeg build checksum did not contain a SHA-256 hash.'
    }
    $ffmpegArchive = Join-Path $mediaStage 'ffmpeg.zip'
    Invoke-WebRequest -Uri $ffmpegArchiveUrl -OutFile $ffmpegArchive -UseBasicParsing
    if ((Get-FileHash -LiteralPath $ffmpegArchive -Algorithm SHA256).Hash -ne $ffmpegHash.ToUpperInvariant()) {
        throw 'The downloaded FFmpeg archive failed official SHA-256 verification.'
    }
    Expand-Archive -LiteralPath $ffmpegArchive -DestinationPath $ffmpegExtractDirectory -Force
    $ffmpegPath = Get-ChildItem -LiteralPath $ffmpegExtractDirectory -Filter 'ffmpeg.exe' -File -Recurse |
        Select-Object -First 1 -ExpandProperty FullName
    if (-not $ffmpegPath) {
        throw 'The verified FFmpeg archive did not contain ffmpeg.exe.'
    }

    $ffmpegSource = Join-Path $mediaStage 'ffmpeg-source.tar.xz'
    Invoke-WebRequest -Uri "https://ffmpeg.org/releases/ffmpeg-$ffmpegVersion.tar.xz" -OutFile $ffmpegSource -UseBasicParsing
    New-Item -ItemType Directory -Path $toolDirectory -Force | Out-Null
    New-Item -ItemType Directory -Path $licenseDirectory -Force | Out-Null
    Copy-Item -LiteralPath $ytDlpPath -Destination (Join-Path $toolDirectory 'yt-dlp.exe') -Force
    Copy-Item -LiteralPath $denoPath -Destination (Join-Path $toolDirectory 'deno.exe') -Force
    Copy-Item -LiteralPath $ffmpegPath -Destination (Join-Path $toolDirectory 'ffmpeg.exe') -Force
    @(
        "$((Get-FileHash -LiteralPath (Join-Path $toolDirectory 'yt-dlp.exe') -Algorithm SHA256).Hash.ToLowerInvariant())  yt-dlp.exe"
        "$((Get-FileHash -LiteralPath (Join-Path $toolDirectory 'deno.exe') -Algorithm SHA256).Hash.ToLowerInvariant())  deno.exe"
        "$((Get-FileHash -LiteralPath (Join-Path $toolDirectory 'ffmpeg.exe') -Algorithm SHA256).Hash.ToLowerInvariant())  ffmpeg.exe"
    ) | Set-Content -LiteralPath (Join-Path $toolDirectory 'SHA256SUMS.txt') -Encoding ASCII
    Copy-Item -LiteralPath $ffmpegSource -Destination (Join-Path $licenseDirectory 'ffmpeg-source.tar.xz') -Force
    Invoke-WebRequest -Uri "https://raw.githubusercontent.com/yt-dlp/yt-dlp/$($ytDlpRelease.tag_name)/LICENSE" `
        -OutFile (Join-Path $licenseDirectory 'yt-dlp-LICENSE.txt') -UseBasicParsing
    Invoke-WebRequest -Uri "https://raw.githubusercontent.com/denoland/deno/$($denoRelease.tag_name)/LICENSE.md" `
        -OutFile (Join-Path $licenseDirectory 'Deno-LICENSE.txt') -UseBasicParsing
    Invoke-WebRequest -Uri 'https://www.gnu.org/licenses/gpl-3.0.txt' `
        -OutFile (Join-Path $licenseDirectory 'GPL-3.0.txt') -UseBasicParsing
    $ffmpegBuildInfo = @"
GoatDM bundled media-tool provenance

yt-dlp: $($ytDlpRelease.tag_name)
Source and license: https://github.com/yt-dlp/yt-dlp/tree/$($ytDlpRelease.tag_name)
Verified Windows executable SHA-256: $ytDlpHash

Deno: $($denoRelease.tag_name)
Source and license: https://github.com/denoland/deno/tree/$($denoRelease.tag_name)
Windows archive SHA-256: $denoHash

FFmpeg: $ffmpegVersion essentials build from Gyan Doshi
Build source, configuration, libraries and licenses: https://www.gyan.dev/ffmpeg/builds/
FFmpeg source archive: https://ffmpeg.org/releases/ffmpeg-$ffmpegVersion.tar.xz
Verified Windows build archive SHA-256: $ffmpegHash
This build is licensed under GPLv3. The matching FFmpeg source archive and GPLv3 license are included.
"@
    Set-Content -LiteralPath (Join-Path $licenseDirectory 'FFmpeg-build-info.txt') -Value $ffmpegBuildInfo -Encoding UTF8
}
finally {
    if (Test-Path -LiteralPath $mediaStage -PathType Container) {
        Remove-Item -LiteralPath $mediaStage -Recurse -Force
    }
}

$setupPath = Join-Path $releaseDirectory 'GoatDM-Setup.exe'
$setupProject = Join-Path $root 'installer\GoatDM.Setup.csproj'
dotnet publish $setupProject `
    --configuration Release `
    --runtime $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    --output $setupPublishDirectory
if ($LASTEXITCODE -ne 0) {
    throw "Installer publish failed with exit code $LASTEXITCODE"
}

$setupApplication = Join-Path $setupPublishDirectory 'GoatDM.Setup.exe'
if (-not (Test-Path -LiteralPath $setupApplication -PathType Leaf)) {
    throw "Installer executable was not found: $setupApplication"
}
Copy-Item -LiteralPath $setupApplication -Destination $setupPath -Force

foreach ($intermediateDirectory in @('app', 'setup')) {
    $intermediatePath = Join-Path $releaseDirectory $intermediateDirectory
    if (Test-Path -LiteralPath $intermediatePath -PathType Container) {
        Remove-Item -LiteralPath $intermediatePath -Recurse -Force
    }
}

$releaseNotes = @'
# GoatDM 1.0

- `GoatDM.exe` is the portable, self-contained Windows x64 build.
- `GoatDM-Setup.exe` is a native setup wizard that installs GoatDM for the current Windows user without administrator access.
- The setup adds a Start Menu shortcut and an uninstall entry in Windows Settings.
- Direct HTTP/HTTPS file/media URLs and public YouTube videos/playlists are supported. Direct downloads use server-supported byte ranges with resumable segment state and single-connection fallback. The page link grabber extracts common file links for user review. Video options include source-derived resolutions, frame rates, audio languages, and subtitles/captions. Playlists are reviewed before selected entries are queued.
- Saved media profiles can set video/audio quality caps, output container, preferred audio language, subtitle languages, automatic captions, and skip-existing behavior. Metalink `.meta4`/`.metalink` files are parsed for HTTP(S) mirrors and optional SHA-256 verification.
- Smart Mode can automatically apply the selected default preset to detected YouTube videos. Playlist links are detected separately and retain the selection/review step.
- Public playlist subscriptions are opt-in and poll every 1, 6, 12, or 24 hours while GoatDM is open; new entries are deduplicated and queued using their saved preset.
- Media progress displays yt-dlp's live percentage or byte-total estimate when available; the progress row remains indeterminate only when the source provides neither.
- Queue features include named quality presets, file categories, category/status/search filters, sorting, JSON import/export, configurable concurrency, scheduled starts, and per-download speed caps. Schedule execution requires GoatDM to remain open.
- yt-dlp, Deno, and FFmpeg are bundled with both the portable release and setup executable after upstream SHA-256 verification. The setup installs them beside GoatDM so YouTube downloads work immediately without a separate tool download. Third-party license notices, FFmpeg GPLv3 text, build provenance, and matching FFmpeg source are installed under `licenses\`.
- The optional browser handoff registers the `goatdm:` link protocol only when enabled in setup. Load the included Chrome/Edge extension from `browser-extension\`; it sends the current page after an explicit click or an individual link after a right-click action, and does not monitor browsing.
- GoatDM does not sign in, bypass DRM, or defeat access controls. Only save media you own or are authorized to download, and follow the source site's terms.
- Use YouTube support only for videos you own or are authorized to save and in accordance with the source site's terms.
- Queue history and preferences are stored in `%LOCALAPPDATA%\GoatDM`; completed files use the selected download directory.
- Third-party tools and source materials are under `tools\` and `licenses\`: [yt-dlp](https://github.com/yt-dlp/yt-dlp), [Deno](https://github.com/denoland/deno), and [Gyan's FFmpeg Windows builds](https://www.gyan.dev/ffmpeg/builds/).

The setup is unsigned. Windows may display a SmartScreen warning until the publisher establishes reputation or signs the installer. Uninstall preserves your download history and preferences.
'@
Set-Content -LiteralPath (Join-Path $releaseDirectory 'README.txt') -Value $releaseNotes -Encoding UTF8
Write-Host "Release ready: $releaseDirectory"

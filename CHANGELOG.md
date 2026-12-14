# Changelog

All notable user-facing changes are documented here.

## Unreleased

## 2.1.1.0 - 2026-12-13

### Improvements

- Tapping a file in Files now opens a preview page instead of going straight to the
  "Look for an app" prompt. Photos open in a swipeable viewer for every photo in the
  folder; videos and music stream in place; PDFs render page by page with zoom; and text
  files display directly. Other files show their OneDrive thumbnail and details with
  Open, Open with…, Save to phone, Open in browser, Copy view link, and File info.
- Open now checks for a registered app first. When none is installed, LiveDrive offers
  Open in browser, Save to phone, Choose an app…, or a Store search for that file type.
- Downloads, saves, and uploads in Files and the photo viewer show percentage progress
  with a Cancel button.
- Opened files keep their real OneDrive file names and are kept as offline copies (up to
  250 MB, newest first) so reopening an unchanged file is instant; the copies are
  cleared when signing in or out.
- The Files list shows thumbnails for photos, videos, and documents, and type-specific
  icons for other files. Returning from a file keeps the current folder and position.
- The hardware Back button now returns from the file preview and photo viewer.
- Scheduled Camera Roll backup now hands photos and videos under 60 MB to Windows
  Background Transfer, OneDrive-style, with up to five uploads continuing after
  LiveDrive's background check ends. Larger videos keep using LiveDrive's resumable
  chunked uploader. The scheduled backup queue shows background upload progress, and a
  new "Allow backup over cellular data" setting (off by default) lets backups continue
  on metered connections instead of waiting for Wi-Fi.
- Scheduled Camera Roll backup now uploads several items per background check within its
  time budget instead of stopping after one, sends large photos and videos in 1.25 MB
  chunks instead of 320 KB, stops before starting a chunk that would not finish in time,
  and skips the duplicate check when resuming an in-progress upload.
- Returning to a cached Photos or Videos page now preserves its displayed grid while
  LiveDrive checks OneDrive for changes; the grid updates only when that check changes
  the media currently being shown, while thumbnail warm-up continues for uncached
  high-quality images.
- Photos, Videos, and album/collection results now use their footer loading indicator
  exclusively, keeping the media grid free of a duplicate central loading message.
- Photos and Videos now retain independent cached grid pages when switching sections,
  returning to each already-rendered library without rebuilding the other view.
- Photos, Videos, and album covers now restore cached thumbnails in a single directory
  scan, preserve high-quality thumbnails over lower-quality versions, and coalesce
  simultaneous thumbnail requests for the same item.
- Cached photo and video thumbnails now survive refreshes and remain on the device until
  their corresponding OneDrive item is deleted, the local library cache is cleared, or
  the 256 MB thumbnail-cache limit requires eviction.
- Camera Backup diagnostics now include a copyable status snapshot for registration,
  enrollment, activation, lock, queue, resumable-upload, outcome, and timing state.
- Scheduled Camera Backup now records a per-device enrollment cutoff and ignores
  automatically discovered Camera Roll files created before that cutoff.
- Large scheduled Camera Roll uploads now send several persisted 320 KiB chunks while
  their background-time budget permits, instead of one chunk per activation.
- Scheduled Camera Backup now re-registers a timer that remains registered but has been
  silent for more than two hours, with repair attempts rate-limited to once every six
  hours.
- Camera Backup diagnostics now summarize queue/retry health and provide a safe Scheduled backup queue viewer. Queued items can be removed after confirmation without deleting the device or OneDrive file.
- Camera Backup now refreshes its scheduled queue count, last result, scan details, and recent-upload history whenever the page opens or LiveDrive resumes.
- Photos and Videos now offer a Month/Year picker for jumping the current grid to a selected date range without changing the library or Collections.
- Drive now offers persistent folder-first sorting by name, last modified date, or size.
- While LiveDrive remains open, Photos and Videos now gradually cache off-screen media
  thumbnails after visible items have loaded, so large libraries do not require manual
  scrolling to prepare later images.
- Album cards now show a representative photo cover using the persistent thumbnail cache.
- Scheduled Camera Roll backup now repairs a missing Windows timer registration whenever
  LiveDrive next opens, rather than requiring the user to toggle backup off and on.
- Large Camera Roll files now persist their Graph upload-session progress and continue
  from the server-confirmed byte range on the next background activation.
- Background Camera Roll discovery now advances through the queue beyond the newest
  twelve items while continuing to prioritize recent captures.
- Camera Backup now keeps a privacy-safe rolling diagnostic log of background
  activations, lock contention, upload progress, cancellation, and failures. The log
  can be copied or cleared from the Camera Backup page.
- **Check Camera Roll now** shows each active upload's percentage beside its filename.
- Photos and Videos now provide a copyable index diagnostic log that records delta-sync
  source folders, video classifications, deletions, and resulting index counts.
- A persisted Settings toggle now hides diagnostic controls by default and reveals the
  Camera Backup, Photos/Videos index, and toast-notification troubleshooting tools only
  when needed.
- The About flyout now places the build number beneath the app name and links the
  ZuneTracks attribution directly to the project GitHub page.

### Fixes

- Opening a photo from Files no longer fails with "The system cannot find the file
  specified" (0x80070002); overlapping loads of the same photo no longer delete each
  other's offline copy.
- Camera Backup no longer shows "Invalid JSON string" and stops uploading after Windows
  ends a background check mid-save. Backup state is now saved atomically, and an
  unreadable state file is discarded (noted in Backup diagnostics) instead of blocking
  the page and scheduled backups.
- Scheduled Camera Backup now treats Windows' `0x800700B7` lock-file result as normal
  lock contention instead of failing before it can process the queue.
- Queue removal now persists the primary scheduled queue separately, so stale retry or
  resumable-session data cannot block removal.
- Scheduled Camera Backup now reconciles a queued file already present in OneDrive before
  uploading, and stops discovering additional files while an existing queue drains.
- Fixed scheduled Camera Backup queue removal crashing when its dialog closes or its
  storage operation cannot complete.
- Fixed the Camera Backup page crashing on Windows 10 Mobile when loading the Scheduled
  backup queue link.
- Camera Backup now records the lock-acquisition checkpoint and handles failures in that
  startup path, so an activation that stops before queue processing can be diagnosed.
- Camera Backup now reports network-originated cancellation as a retryable pause instead of displaying a raw `TaskCanceledException` resource key.
- Scheduled Camera Backup now keeps temporarily unavailable Camera Roll files queued and retries them with a capped backoff instead of discarding them.
- Fixed Camera Backup diagnostics crashing when opened after the log is cleared.
- Fixed navigation items not reopening their pages after visiting Account & Settings.
- Fixed photo and video long-press menus opening twice on Windows 10 Mobile after release.
- Removed selected-media queue separators that resembled empty progress bars.
- Manual uploads now hide the active queue row, avoiding a duplicate filename beneath the
  overall progress panel while leaving later queued files visible.
- Manual upload progress no longer repeats a percentage in its heading, preventing long
  filenames from truncating the status text.
- Large Camera Roll uploads now use Mobile-sized resumable-upload chunks instead of
  attempting multi-megabyte requests that can exceed the Windows 10 Mobile background
  execution budget.
- Scheduled Camera Roll work is now limited to one queued item or resumable-upload
  chunk per activation, avoiding multi-file runs that exhaust Mobile background time.
- Fixed the Camera Roll background lock expiring while a legitimate upload is running.
- Fixed valid `.mp4` and `.mov` videos being excluded from Videos when Microsoft Graph
  does not provide a usable video MIME type.
- Added Remove from album for album members. This removes only the LiveDrive album
  membership and leaves the original OneDrive file unchanged.

## 1.8.0.0 - 2026-10-01

### Improvements

- Drive folders now open directly when tapped. The Drive page shows the current folder
  path, offers an enabled Back command when a parent folder is available, and keeps
  folders ahead of files in each listing.
- Drive now starts in a clean browse mode without selection checkboxes. Use Select to
  enable multi-item commands and Done to return to normal browsing.
- Upload now adds the selected file to the Drive folder currently being viewed.
- Tapping a photo now opens an in-app viewer. Swipe horizontally, use the previous and
  next commands, or use keyboard navigation to browse photos in the current filtered
  and sorted gallery order. Videos retain their existing playback behavior.
- Photos and Videos restore their cached gallery immediately after reopening, so cached
  thumbnails appear without waiting for a library or network scan.
- Thumbnail caching now uses a shared, two-item foreground queue that continues while
  navigating between Photos and Videos and stops on app suspension. Missing or evicted
  visible thumbnails are recovered without blocking the cached grid.

### Fixes

- Fixed cached thumbnails being unnecessarily discarded when OneDrive reports unchanged
  media during delta synchronization.
- Fixed the Photos and Videos gallery displaying an expected OperationCanceled message
  while navigating between pages.
- Fixed the Drive page failing to load on Windows 10 Mobile when selection mode is off.
- Corrected all shared-gallery loading and status messages to say Photos or Videos for
  the active media view.

## 1.7.5.0 - 2026-09-22

### Fixes

- Made scheduled Camera Roll backup reliable on Windows 10 Mobile by using a durable
  background queue, cancellation-aware uploads, and short bounded upload batches.
- Scheduled backup now uploads up to five queued Camera Roll items per background run
  and resumes remaining items on the next eligible run.
- Enabling Camera Roll backup now requests an immediate background check that can
  continue after the app is minimized or closed.

## 1.7.4.0 - 2026-09-21

### Fixes

- Background Camera Roll backup now persists a small queue of recent files and uploads
  up to five items per run, instead of rescanning the entire library and listing the full
  OneDrive destination before every upload. Runs can now make durable progress within
  Windows 10 Mobile's short background execution budget.
- Background uploads now cancel in-flight Graph requests when Windows ends the task,
  skip optional Live Tile refresh work, and prevent overlapping timer and requested
  runs from modifying the pending queue at the same time.
- Enabling scheduled Camera Roll backup now requests an immediate background check,
  so the first backup can continue after LiveDrive is minimized or closed instead of
  requiring the app to remain open.
- Scheduled Camera Roll backups now submit their completion notification immediately
  after uploads finish, before the optional Live Tile refresh. A slow Tile refresh can
  no longer prevent the notification from reaching constrained Windows 10 Mobile
  background tasks.
- The scheduled-backup status now records the Windows cancellation reason when it is
  available, and the notification diagnostic records when upload completion is reached
  before a toast is submitted.

## 1.7.3.0 - 2026-09-21

### Features

- Camera Roll backup results now report how many items were uploaded, skipped,
  and failed, along with the reason for the first failure.

### Fixes

- Fixed the app installing from the Store on Windows 10 Mobile but closing
  immediately after the splash screen. The package required a Visual C++ runtime
  version newer than Mobile devices can obtain, so the dependency was never
  satisfied on the device. Store packages now require a version available on
  Mobile. Desktop installs and sideloading were not affected.
- Fixed a single problem file being able to stop an entire scheduled Camera Roll
  backup. Remaining files now continue to upload, while cancelling a backup still
  stops the run immediately.
- Fixed the background backup component being compiled against an older .NET
  framework package than the main app, which produced a mixed runtime closure
  inside a single Store package and could cause Store-side .NET Native
  compilation to fail. Windows 10 Mobile compatibility is unchanged.
- Fixed Store submissions failing .NET Native compilation in the Store's cloud
  compiler. The submitted package declared a Windows 10 Mobile minimum version
  while also requesting a .NET Native runtime that only exists on newer Windows
  releases, so the Store had no valid toolchain to build it with. The app now
  targets a single consistent platform version, and Windows 10 Mobile support is
  retained.
- Fixed Store submissions still failing .NET Native compilation because the
  uploaded package omitted the Windows Runtime metadata file that the Store's
  cloud compiler needs to rebuild the app. It is now included in Store packages,
  while sideload packages continue to exclude it.

## 1.6.0 - 2026-09-17

### Features

- Added separate **Photos** and **Videos** library views, with independently filtered
  image and video grids.
- Added **Manage folders** to add or remove OneDrive folders included in the media
  library after initial setup.
- Added LiveDrive-defined photo albums that synchronize between LiveDrive devices,
  plus month-based and **On this day** collections.
- Added photo/video actions for viewing, adding photos to albums, saving, sharing,
  copying, moving, deleting, and viewing **File info**.
- Added desktop right-click context menus for Drive items and photo/video tiles,
  while retaining touch long-press menus on Mobile.
- Added the **File info** dialog with filename, type, size, creation and modified
  dates, photo-taken date, and OneDrive location.
- Added OneDrive storage-usage indicators in navigation and Account & Settings.
- Added optional Live Tile modes for storage usage, recent files, a selected photo,
  and a selected album, including a manual tile refresh action.
- Added Camera Roll backup controls: **Check Camera Roll now** and an opt-in,
  best-effort 15-minute scheduled scan for supported photos and videos.
- Added scanning of accessible SD-card **Camera Roll** folders for Camera Roll backup.
- Added scan and upload stage updates to manual Camera Roll checks.
- Added the last-started date and time for manual and scheduled Camera Roll scans.
- Moved scheduled Camera Roll backup to a separate background process, isolating it
  from the foreground LiveDrive app.
- Added an in-app notification diagnostic that submits a test toast and records the
  device notification setting plus the toast submission result or error.
- Added a styled **About LiveDrive** button in Account & Settings.
- Added cache-backed large thumbnails for the media grid.

### Fixes

- Fixed Camera Roll backup and folder listings missing files when a OneDrive folder
  spans multiple Microsoft Graph result pages.
- Increased the durable local thumbnail cache to 128 MB and prefer valid local medium
  and large thumbnail files over remote OneDrive URLs, with oldest cached files evicted
  first when the limit is exceeded.
- Fixed photo album membership persistence when adding newly discovered media.
- Fixed album picker selection and Lumia theme rendering issues.
- Fixed album counts that could include unavailable or stale item IDs.
- Fixed media-index persistence so filtering the Photos or Videos view cannot remove
  the other media type from the shared index.
- Fixed deletion wording to use **file/files**, correctly covering photo, video, and
  mixed selections.
- Fixed removal of indexed media and cached thumbnails when OneDrive reports an item
  deleted or moved out of a selected folder.
- Added thumbnail-file synchronization and transient-network retries to prevent
  cache access conflicts and improve refresh reliability.
- Fixed opaque transient HTTP errors during photo and video thumbnail loading by
  retrying thumbnail requests and keeping the media grid usable if they fail.
- Fixed a Mobile startup XAML parsing crash caused by an unsupported File info icon.
- Fixed image-based Live Tiles to include Mobile-compatible medium and wide bindings
  without filename overlays.
- Improved selected-photo and album Live Tile image quality by using cached large
  thumbnails.
- Limited SD-card Camera Roll discovery to likely camera-folder paths, preventing a
  manual check from traversing an entire removable drive.
- Fixed Camera Roll backup history exceeding the Windows Phone application-settings
  size limit after repeated scans.
- Fixed Camera Roll uploads creating renamed copies of files already present in the
  LiveDrive Camera Roll folder.

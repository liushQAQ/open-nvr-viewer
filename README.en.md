# OpenNVR Viewer

An **open-source (MIT), free, local-first** Windows NVR client inspired by *GDZ NVR Viewer*.
It keeps everything the original viewer does (ONVIF / Hikvision ISAPI / manual RTSP, mosaic & single view,
main/sub stream, floating & fullscreen, snapshots, 8× zoom, auto-reconnect, tray, global hotkey `Ctrl+Alt+K`,
DPAPI-protected passwords) and adds:

- **Live viewing only, nothing recorded on this PC** – since 1.3.0 the UI no longer records, stores or exports video; snapshots remain.
- **NVR-side playback (recorder playback)** – since 1.4.0: pick a camera, pick a date, and play the recordings stored on the NVR itself.
  Hikvision ISAPI recorders return the day's record list (segment list + green timeline blocks); Uniview and Dahua NVRs are played straight from the timeline.
  Pause / resume, stop, 0.5×–8× speed, snapshot and download a chosen start/end range (over 1 hour suggests downloading on the NVR); the playback position and timeline cursor are calibrated against the camera OSD timestamp shown on the picture (local offline OCR), so they match the real recording time. The stream comes from the NVR, nothing is recorded by this PC.
- **Subnet scan** – scan an IP range (CIDR / `a.b.c.d-e` / full range / single IP, multiple ranges, up to 2048 addresses),
  identify NVRs and cameras (ONVIF, Hikvision ISAPI, Dahua CGI, RTSP fingerprints), tick several results and add them in one go.
- **NVR (recorder) protocols** – ONVIF + Hikvision ISAPI + **Dahua CGI** (`magicBox.cgi` / `ChannelTitle`), with automatic fallback.
- **Uniview (ULUCU/UNV) real channel names** – read from the recorder's LAPI channel table instead of ONVIF channel codes (`00500` → `Front Gate`).
- **Pick only some NVR channels** – check-box list of discovered cameras/channels when adding or editing a device.
- **Polling plans (custom, multiple)** – create / duplicate / delete named plans (e.g. plan A, plan B), each with its own
  cameras (whole NVRs or single channels), 5–3600 s interval, 1/4/6/9/16 tiles per screen and tour quality
  (auto: main for 1/4-way, sub for 6/9/16-way; HD: always main; low: always sub); manual "Next group" / "Stop polling".
- **Live directories (custom groups)** – toolbar **Directory** dropdown filters the live mosaic & single view; in **Manage directories…**
  each directory can include whole NVRs or single channels, plus a one-click **From NVRs** helper (one directory per NVR).
- **Per-directory layout memory** – each directory remembers its own columns, page size, mosaic/single mode, page and selected camera across restarts.
- **Live search, favourites & wall mode** – single view filters by camera or NVR name; favourite cameras are starred and sorted first; optional 1×–8× wheel zoom; **Wall mode** hides the app chrome without adding streams (Esc to exit). Fullscreen (“全” or double-click) keeps only the focused stream and always switches it to the main stream for maximum picture quality; Auto main-stream in single view remains an optional off-by-default setting.
- **Adjustable live-stream cap** – toolbar **Live** dropdown (1–25, default 9); tiles above the cap stay paused and can be started individually with Play.
- **Window controls** – top-right **Always on top**, **Tray**, **Minimize**, **Maximize / Restore**, **Close**; the window is always clamped inside the screen work area (high-DPI safe) and can be resized by dragging any edge; video tiles fill their panes edge to edge and follow resizes.
- **In-app updates** – since 1.4.7: Settings has **Check for updates**, startup auto-check, automatic download and SHA-256 verification; when a new release is found a dialog shows the notes and **Update & Restart** replaces the app files and restarts, keeping settings.
- Chinese / English UI.

![Live view](docs/live.png)

![Subnet scan](docs/scan.png)

![Polling](docs/polling.png)

## Quick start

1. Download `OpenNvrViewer-1.4.18-win-x64.zip` and extract it (self-contained: .NET 8 runtime + LibVLC included).
2. Run `OpenNvrViewer.exe`, open **Devices**:
   - **Scan network…** – enter an IP range (e.g. `192.168.1.0/24` or `192.168.1.1-254`), click **Start scan**;
     optional username/password verifies login and reads model / channel count. Tick devices and click **Add selected (N)**.
   - **Add device** – choose ONVIF / Hikvision ISAPI / **Dahua NVR (CGI)** / manual RTSP, enter address and credentials,
     click **Test & fetch cameras**. Discovered cameras/channels are shown as a check-box list (select all / none);
     only ticked channels are kept, and you can re-tick them later when editing the device.
3. **Live** page: buttons per tile = Play/Stop · Main/sub · Snapshot · Fullscreen · More (Float, Hide/restore, Reconnect, Favourite).
   Press and hold the left button on the header or live picture for about 0.6 s before moving to reorder; a lightweight camera title card then floats under the pointer. Hovering or a quick click never starts a drag, and the cursor stays a normal arrow (no cross/move cursor); each directory remembers its own columns, page size, mosaic/single mode, page and selected camera.
   - **Single view**: search by camera or NVR name; wheel zoom 1×–8× (reuses the existing digital zoom, no extra stream); double-click toggles fullscreen or resets zoom. Fullscreen (“全” or double-click) stops the other tiles and switches this one remaining stream to main for maximum clarity; leaving fullscreen restores the normal sub-stream policy.
   - **Wall mode**: enters clean fullscreen without adding connections or streams; Esc or the floating exit button returns.
   - Optional **Auto main stream in single view** (off by default) switches only the focused single-view stream to main and back to sub on return to mosaic. Fullscreen ignores this option and always uses the main stream.
   - **Directory**: filter the live view by a custom directory (Manage directories… → whole NVRs or single channels, or **From NVRs** for one directory per NVR).
   - **Tour…** (polling plans): create / duplicate / delete plans, each with its own name, cameras, interval, tiles per screen and tour quality (Auto: main stream for 1/4-way pages, sub for 6/9/16-way; HD: always main; Low: always sub); pick a plan and click **Start tour**.
     The status bar shows the plan, current group and **Next** / **Stop polling**.
   - **Live** dropdown: max tiles playing at once (1–25, default 9); extra tiles stay paused with a Play button.
   - The toolbar right side holds **Hidden (N)** (when needed), **Wall mode** and **Reconnect all**; filter controls wrap in their own column, so nothing overlaps on narrow windows.
4. Snapshots go to `%USERPROFILE%\Pictures\OpenNvrViewer\Snapshots\` by default (configurable in Settings). FFmpeg is not needed.
5. **Playback** page: choose a camera (`device · camera`) and a date, then click Search recordings (query).
   - Hikvision ISAPI: the day's recorded segments are listed on the left and drawn in green on the 24 h timeline; click a segment or anywhere on the timeline to play.
   - Uniview / Dahua NVRs: no segment list — click the timeline or Play and the recorder is asked for that time (10-minute windows, auto-continues).
   - Controls: Play / Pause / Resume, Stop, Snapshot (`_PB_` suffix), Download (choose start/end date-time, defaults to the current picture time), speed 0.5×–8×; the position clock is shown on the right and calibrated against the OSD time on the video (local offline OCR, falls back to the first-frame clock if no readable OSD exists).
   - The playback calendar pre-queries which days of the month have recordings (bright = recordings, dim = none); no need to press Play first.
   - Playback URLs: Hikvision `/Streaming/tracks/<ch*100+1>/?starttime=…Z&endtime=…Z`, Uniview `/c<ch>/b<unix>/e<unix>/replay/`, Dahua `/cam/playback?channel=…&starttime=…` (TCP forced). Manual-RTSP / plain ONVIF cameras report "playback unsupported". Opening Playback stops live streams.

## Privacy & security

- No telemetry, statistics, accounts, cloud storage or ads. The only non-NVR traffic is the optional update check (enabled by default): it fetches the public GitHub `version.json` and, when a newer version exists, the release zip (SHA-256 verified). No device, config or usage data is uploaded. Auto-check and auto-download can be turned off in Settings.
- Passwords are encrypted with Windows DPAPI (CurrentUser) before being written to `config.json`;
  credentials typed into the scan dialog are only used in memory and never stored.
- HTTPS certificates are pinned on first use (SHA-256 fingerprint) and rejected if they change.
- See [PRIVACY.md](PRIVACY.md) and [SECURITY.md](SECURITY.md).

## Build from source

Requires Windows 10/11 x64 and the .NET 8 SDK.

```powershell
dotnet build OpenNvrViewer.sln -c Release
dotnet run --project src\OpenNvrViewer.Tests -c Release          # 21 unit/mock groups
# with a real RTSP integration test (mediamtx + ffmpeg) – 22 groups in total:
dotnet run --project src\OpenNvrViewer.Tests -c Release -- --integration --mediamtx <path\to\mediamtx.exe>
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -Version 1.4.18   # -> dist\OpenNvrViewer-1.4.17-win-x64.zip + SHA256SUMS
```

## Command line

- `--data-dir <dir>` – store `config.json` in a custom folder (portable mode).
- `--minimized` – start hidden in the tray (used by autostart).

## Limitations

Windows only; live view / snapshot / polling / NVR-side playback (no local recording UI, no PTZ, no mobile app, no central multi-host management);
playback needs the recorder's RTSP replay protocol (Hikvision ISAPI, Uniview NVR, Dahua NVR; manual RTSP and plain ONVIF cameras are not supported);
record lists exist only on Hikvision ISAPI – Uniview/Dahua play by requested time window (10 min each) and report "no recording" after ~9 s when the device refuses;
playback position is calibrated from the camera OSD timestamp on the picture by local offline OCR (falls back to wall clock when no OSD can be read), seeking re-opens the stream, video only (no audio);
zoom is a stepping button without panning;
RTSP pull only; Dahua protocol needs CGI/HTTP enabled on the device (use ONVIF or manual RTSP otherwise);
at most 2048 addresses per subnet scan; polling switches whole screens group by group; a bare TCP accept without any HTTP/RTSP answer is not reported (proxy TUN adapters such as Clash Meta accept every connection locally).

## License

[MIT](LICENSE) © 2026 liushQAQ · <https://github.com/liushQAQ>

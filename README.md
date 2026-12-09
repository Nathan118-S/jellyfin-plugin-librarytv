# Library TV for Jellyfin

Turns your own library into always-on **Live TV** channels:

- **Movies**: one channel that never stops playing movies. The whole collection airs, then reshuffles and airs again.
- **One channel per TV series**: episodes air in order (or shuffled), looping forever.

The channels show up in Jellyfin's normal **Live TV** section, with a full programme guide, on every client
(web, Android TV, Roku, Swiftfin, etc.). Tune in at any time and you land mid-programme, like real TV.

## Install

1. In Jellyfin, go to **Dashboard → Plugins → Repositories** (on some versions: *Plugins → Catalog → ⚙ Settings*)
   and add a repository:
   - **Name:** Library TV
   - **URL:** `https://nathan118-s.github.io/jellyfin-plugin-librarytv/manifest.json`

     (If that address is blocked on your network, this one serves the same files:
     `https://raw.githubusercontent.com/Nathan118-S/jellyfin-plugin-librarytv/main/manifest.json`)
2. Open the **Catalog**, find **Library TV** under *Live TV*, and click **Install**.
3. Restart Jellyfin.

The plugin then adds itself to Live TV on its own: an **M3U tuner** and an **XMLTV guide**, both named
Library TV under *Dashboard → Live TV*. After a minute or so, open **Live TV** in any client.

**Manual install:** download `release/librarytv_1.0.1.0.zip`, unzip it into a new folder named
`LibraryTV_1.0.1.0` inside Jellyfin's plugin folder (Docker: `/config/plugins/`; Linux: `/var/lib/jellyfin/plugins/`;
Windows: `%ProgramData%\Jellyfin\Server\plugins\`), then restart Jellyfin.

Requires **Jellyfin 12.0 or newer**.

## Settings

*Dashboard → Plugins → Library TV*:

| Setting | Default |
|---|---|
| Movie channel on/off, name, number | on, "Movies", 1 |
| Series channels on/off, first number | on, 2 |
| Minimum episodes for a series to get a channel | 1 |
| Shuffle episodes / include specials | off / off |
| Libraries to use | all |
| Turn individual series' channels off | (list under *Lineup*) |
| Resolution, frame rate, bitrates | 1080p, 30 fps, 6 Mbit/s, 192 kbit/s |
| Video encoder | libx264 (NVENC, Quick Sync, AMF, VideoToolbox available) |
| Preferred audio language | file default |
| Guide days | 3 |

The *Lineup* section shows every channel and what's on right now.

Channel numbers are sticky: a new series gets the next free number, and existing channels keep theirs.

## How it works

- **Schedule.** Each channel's rotation loops forever from a fixed start date (the anchor). What's on at any
  moment is computed from the clock, so the guide and the stream always agree, every viewer sees the same
  thing, and nothing has to be stored.
- **Stream.** When a channel is tuned, the plugin starts Jellyfin's ffmpeg at the scheduled position in the
  current file. When that item ends, it moves on to the next. Every item is normalized to the same
  H.264/AAC MPEG-TS format with a continuous timeline, so it plays as one unbroken stream.
  Videos with a different aspect ratio are letterboxed, and files without audio get silence.
- **Live TV integration.** The plugin serves `/LibraryTv/channels.m3u`, `/LibraryTv/guide.xml` and
  `/LibraryTv/stream/<channel>.ts`. Jellyfin's built-in M3U tuner and XMLTV guide read them. Stream sharing is on,
  so several people watching the same channel share one encode.
- **Library changes.** About a minute after a scan adds or removes items, the lineup is rebuilt and
  Jellyfin's guide refresh runs.

## Good to know

- **CPU:** each channel being watched runs one live encode. Software x264 at 1080p takes roughly one or two
  CPU cores. A hardware encoder, or 720p, makes this much lighter.
- **Schedule shifts when the library changes.** Adding an episode or movie changes the rotation's length,
  so what's on later moves. The guide is refreshed automatically to match.
- **HDR** sources are not tone-mapped, so their colours look washed out. **Subtitles** are not shown.
- Only regular video files are aired: no ISO/Blu-ray folders, `.strm` files or extras.
- The playlist, guide and stream URLs need no login, because Jellyfin's tuner can't send one. Instead they
  carry a random secret key and return 404 without it. Jellyfin's own log prints these URLs.
- **Reverse proxy or HTTPS-only setups:** if Jellyfin can't reach itself at the detected address, set
  *Server URL as seen by Jellyfin itself* (e.g. `http://127.0.0.1:8096`).
- To remove it: uninstall the plugin, then delete the *Library TV* tuner and guide under *Dashboard → Live TV*.

## Build

Requires the .NET 10 SDK.

```bash
dotnet build Jellyfin.Plugin.LibraryTv/Jellyfin.Plugin.LibraryTv.csproj -c Release
```

The output is a single `Jellyfin.Plugin.LibraryTv.dll` in `Jellyfin.Plugin.LibraryTv/bin/Release/net10.0/`.

```bash
dotnet test
```

The tests cover the scheduler and the guide/playlist output. They also run real ffmpeg (needs `ffmpeg` and
`ffprobe` on PATH) to check that mismatched clips join into one continuous stream.

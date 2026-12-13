# Discord Compressor

Drop a video clip on a small window and get a copy under **10 MB**, ready to paste into Discord.

- **Drag and drop** clips onto the window or its desktop icon, or click to browse. Several at once works too.
- **Fast:** uses your NVIDIA GPU's video encoder (NVENC), so most clips take a few seconds. It falls back to the CPU (x264) on other graphics cards.
- **Fits the limit:** it works out the bitrate from the clip's length, aims for 9.5 MB, and if a clip lands over the limit it re-encodes slightly smaller.
- **Stays watchable:** longer clips automatically drop resolution and frame rate (1080p60 → 720p60 → 720p30 → 480p → 360p) instead of turning into blocky mush. Clips are never upscaled, and vertical videos stay vertical.
- **Clipboard ready:** the finished file is copied to your clipboard. Click into a Discord chat and press **Ctrl+V**.
- The output is saved next to the original as `yourclip_discord.mp4`. The original is never touched. Clips already under 10 MB are passed through as they are.

## Install

1. Install **ffmpeg** (the free video tool that does the encoding). In PowerShell:
   ```powershell
   winget install Gyan.FFmpeg
   ```
   Or put `ffmpeg.exe` and `ffprobe.exe` in the same folder as `DiscordCompressor.exe`.
2. Download `DiscordCompressor-win-x64.zip` from [Releases](../../releases), unzip it anywhere, and run `DiscordCompressor.exe`. No .NET install is needed for the release build.

## How much fits in 10 MB?

| Clip length | Roughly what you get |
|---|---|
| up to ~12 s | 1080p 60fps |
| ~12–24 s | 720p 60fps |
| ~24–45 s | 720p 30fps |
| ~45 s–1½ min | 480p 30fps |
| ~1½–3 min | 360p 30fps |
| longer | 240p 24fps (consider trimming) |

Fast-moving or noisy footage needs more bitrate than this, so it looks softer at the same size.

## Build from source

Needs the [.NET 11 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
cd src
dotnet publish -c Release -o ..\app
```

Release build (single self-contained .exe):

```powershell
cd src
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ..\release
```

`DiscordCompressor.exe --cli <file>` compresses a file without the window and writes the result to `<file>.result.txt` (used for testing).

## Code layout

- `src/Compressor.cs`: finds ffmpeg, probes the clip, plans bitrate/resolution/fps, runs the encode, and checks the size.
- `src/MainForm.cs`: the drag-and-drop window.
- `src/Program.cs`: entry point (window, launch-argument files, `--cli` mode).

## License

MIT: use, copy, modify, share or sell your copy however you like. Just keep the copyright and license notice in it. See [LICENSE](LICENSE).

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DiscordCompressor;

record ProbeInfo(double Duration, int Width, int Height, double Fps, bool HasAudio);

record EncodePlan(int VideoKbps, int AudioKbps, int ShortSide, int Fps, string Label);

/// <summary>Finds ffmpeg, plans bitrates, and runs the encode with size checks.</summary>
static class Compressor
{
    // Discord's free limit is 10 MB. Aim lower so container overhead never pushes us over.
    public const long TargetBytes = 9_500_000;
    public const long HardLimitBytes = 9_900_000;

    static readonly Lazy<string?> FfmpegPath = new(() => FindTool("ffmpeg.exe"));
    static readonly Lazy<string?> FfprobePath = new(() => FindTool("ffprobe.exe"));
    static bool? _nvencWorks;

    public static string? Ffmpeg => FfmpegPath.Value;
    public static string? Ffprobe => FfprobePath.Value;

    static string? FindTool(string exe)
    {
        var candidates = new List<string> { Path.Combine(AppContext.BaseDirectory, exe) };

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim(), exe));

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(local, "Microsoft", "WinGet", "Links", exe));

        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        // winget's own package folder (e.g. Gyan.FFmpeg_...\ffmpeg-8.0-full_build\bin\ffmpeg.exe)
        var pkgs = Path.Combine(local, "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(pkgs))
        {
            foreach (var pkg in Directory.GetDirectories(pkgs, "*FFmpeg*"))
            {
                var hit = Directory.EnumerateFiles(pkg, exe, SearchOption.AllDirectories).FirstOrDefault();
                if (hit != null) return hit;
            }
        }
        return null;
    }

    public static ProbeInfo Probe(string file)
    {
        var json = RunCapture(Ffprobe!, new[]
        {
            "-v", "error", "-show_entries",
            "format=duration:stream=codec_type,width,height,avg_frame_rate,r_frame_rate,duration",
            "-of", "json", file
        });
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        double duration = 0;
        if (root.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("duration", out var d))
            double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);

        int w = 0, h = 0; double fps = 30; bool audio = false, video = false;
        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = s.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
                if (type == "audio") audio = true;
                if (type == "video" && !video)
                {
                    video = true;
                    w = s.TryGetProperty("width", out var ww) ? ww.GetInt32() : 0;
                    h = s.TryGetProperty("height", out var hh) ? hh.GetInt32() : 0;
                    var rate = ParseRate(s, "avg_frame_rate") ?? ParseRate(s, "r_frame_rate");
                    if (rate is > 0 and < 1000) fps = rate.Value;
                    if (duration <= 0 && s.TryGetProperty("duration", out var sd))
                        double.TryParse(sd.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
                }
            }
        }
        if (!video) throw new Exception("That file has no video in it.");
        if (duration <= 0) throw new Exception("Couldn't read the clip's length.");
        return new ProbeInfo(duration, w, h, fps, audio);
    }

    static double? ParseRate(JsonElement s, string key)
    {
        if (!s.TryGetProperty(key, out var r)) return null;
        var parts = (r.GetString() ?? "").Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b > 0)
            return a / b;
        return null;
    }

    /// <summary>Picks bitrates, resolution and frame rate so the clip fits and stays watchable.</summary>
    public static EncodePlan Plan(ProbeInfo info, double sizeScale = 1.0)
    {
        double totalKbps = TargetBytes * 8 / 1000.0 / info.Duration * sizeScale;

        int audioKbps = !info.HasAudio ? 0 : totalKbps switch
        {
            > 3000 => 128,
            > 1000 => 96,
            > 400 => 64,
            _ => 32,
        };
        int videoKbps = (int)((totalKbps - audioKbps) * 0.96); // ~4% for the mp4 container
        if (videoKbps < 50) videoKbps = 50;

        // Quality ladder: the less bitrate per second, the smaller and choppier we go.
        (int side, int maxFps) = videoKbps switch
        {
            >= 6000 => (1080, 60),
            >= 3000 => (720, 60),
            >= 1500 => (720, 30),
            >= 700 => (480, 30),
            >= 300 => (360, 30),
            _ => (240, 24),
        };

        int srcShort = Math.Min(info.Width, info.Height);
        if (srcShort > 0 && srcShort < side) side = srcShort; // never upscale
        int fps = (int)Math.Round(Math.Min(info.Fps, maxFps));
        if (fps < 1) fps = 30;

        string label = $"{side}p {fps}fps, {videoKbps} kbps video";
        return new EncodePlan(videoKbps, audioKbps, side, fps, label);
    }

    public static bool NvencAvailable()
    {
        if (_nvencWorks.HasValue) return _nvencWorks.Value;
        try
        {
            // Tiny test encode: works only if the GPU driver supports NVENC.
            var p = Start(Ffmpeg!, new[]
            {
                "-hide_banner", "-v", "error", "-f", "lavfi", "-i", "color=black:s=256x256:d=0.2",
                "-c:v", "h264_nvenc", "-f", "null", "-"
            });
            p.StandardError.ReadToEnd();
            p.WaitForExit();
            _nvencWorks = p.ExitCode == 0;
        }
        catch { _nvencWorks = false; }
        return _nvencWorks.Value;
    }

    /// <summary>Encodes, checks the size, and retries smaller if it came out too big.</summary>
    public static string Compress(string input, IProgress<(double pct, string status)> progress, CancellationToken ct)
    {
        var info = Probe(input);

        // Already small enough and in a format Discord plays inline: just send the original.
        var ext = Path.GetExtension(input).ToLowerInvariant();
        if (new FileInfo(input).Length <= HardLimitBytes && ext is ".mp4" or ".webm" or ".mov")
        {
            progress.Report((1, "Already under 10 MB, no compression needed."));
            return input;
        }

        var output = OutputPath(input);
        bool gpu = NvencAvailable();

        double scale = 1.0;
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            var plan = Plan(info, scale);
            string pass = attempt == 1 ? "" : $" (retry {attempt - 1}, a bit smaller)";
            progress.Report((0, $"Compressing{pass}: {plan.Label}"));

            Encode(input, output, info, plan, gpu, p => progress.Report((p, $"Compressing{pass}: {plan.Label}")), ct);

            long size = new FileInfo(output).Length;
            if (size <= HardLimitBytes) return output;

            // Overshot: shrink the budget by how much we missed, plus a margin.
            scale *= (double)TargetBytes / size * 0.95;
        }
        throw new Exception("Couldn't get it under 10 MB. Try trimming the clip shorter.");
    }

    static string OutputPath(string input)
    {
        var dir = Path.GetDirectoryName(input)!;
        var name = Path.GetFileNameWithoutExtension(input) + "_discord.mp4";
        var path = Path.Combine(dir, name);
        try
        {
            // Make sure we can write next to the original; otherwise use the Videos folder.
            using (File.Open(path, FileMode.OpenOrCreate, FileAccess.Write)) { }
            return path;
        }
        catch
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            return Path.Combine(videos, name);
        }
    }

    static void Encode(string input, string output, ProbeInfo info, EncodePlan plan, bool gpu,
                       Action<double> onProgress, CancellationToken ct)
    {
        bool landscape = info.Width >= info.Height;
        string scale = landscape ? $"scale=-2:{plan.ShortSide}" : $"scale={plan.ShortSide}:-2";
        string vf = $"{scale}:flags=lanczos,fps={plan.Fps},format=yuv420p";

        var args = new List<string> { "-hide_banner", "-y", "-i", input, "-vf", vf, "-map", "0:v:0" };
        if (plan.AudioKbps > 0) args.AddRange(new[] { "-map", "0:a:0?" });

        string b = $"{plan.VideoKbps}k";
        string max = $"{(int)(plan.VideoKbps * 1.5)}k";
        string buf = $"{plan.VideoKbps * 2}k";
        if (gpu)
            args.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p7", "-tune", "hq", "-rc", "vbr",
                                  "-multipass", "fullres", "-b:v", b, "-maxrate", max, "-bufsize", buf,
                                  "-spatial-aq", "1", "-temporal-aq", "1", "-rc-lookahead", "32", "-bf", "3" });
        else
            args.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-b:v", b,
                                  "-maxrate", max, "-bufsize", buf });

        if (plan.AudioKbps > 0)
            args.AddRange(new[] { "-c:a", "aac", "-b:a", $"{plan.AudioKbps}k", "-ac", "2" });
        else
            args.Add("-an");

        args.AddRange(new[] { "-movflags", "+faststart", "-progress", "pipe:1", "-nostats", output });

        var p = Start(Ffmpeg!, args);
        var errTail = new StringBuilder();
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (errTail) { errTail.AppendLine(e.Data); if (errTail.Length > 4000) errTail.Remove(0, errTail.Length - 4000); }
        };
        p.BeginErrorReadLine();

        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        string? line;
        while ((line = p.StandardOutput.ReadLine()) != null)
        {
            if (line.StartsWith("out_time_us=") || line.StartsWith("out_time_ms="))
            {
                // Both keys are in microseconds in ffmpeg's -progress output.
                if (long.TryParse(line[(line.IndexOf('=') + 1)..], out var us) && us > 0)
                    onProgress(Math.Clamp(us / 1_000_000.0 / info.Duration, 0, 1));
            }
        }
        p.WaitForExit();
        ct.ThrowIfCancellationRequested();
        if (p.ExitCode != 0)
        {
            string tail; lock (errTail) tail = errTail.ToString();
            var lastLines = string.Join("\n", tail.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(4));
            throw new Exception("ffmpeg failed:\n" + lastLines);
        }
    }

    static Process Start(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi) ?? throw new Exception("Couldn't start " + exe);
    }

    static string RunCapture(string exe, IEnumerable<string> args)
    {
        var p = Start(exe, args);
        var errTask = p.StandardError.ReadToEndAsync();
        var outText = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception("Couldn't read that video: " + errTask.Result.Trim());
        return outText;
    }
}

using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShieldDM.NativeHost;

internal static class Program
{
    private const string PipeName = "ShieldDM_IPC_Pipe";

    public static async Task<int> Main()
    {
        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();

        while (true)
        {
            string? requestJson = await ReadMessageAsync(stdin);
            if (requestJson is null)
                break; // EOF (browser closed host)

            string responseJson = await HandleRequestAsync(requestJson);
            await WriteMessageAsync(stdout, responseJson);
        }

        return 0;
    }

    private static async Task<string?> ReadMessageAsync(Stream stdin)
    {
        byte[] lenBuf = new byte[4];
        int readTotal = 0;
        while (readTotal < 4)
        {
            int n = await stdin.ReadAsync(lenBuf.AsMemory(readTotal, 4 - readTotal));
            if (n == 0) return null;
            readTotal += n;
        }

        int msgLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (msgLen <= 0 || msgLen > 16 * 1024 * 1024)
            return null;

        byte[] msgBuf = new byte[msgLen];
        int offset = 0;
        while (offset < msgLen)
        {
            int n = await stdin.ReadAsync(msgBuf.AsMemory(offset, msgLen - offset));
            if (n == 0) return null;
            offset += n;
        }

        return Encoding.UTF8.GetString(msgBuf);
    }

    private static async Task WriteMessageAsync(Stream stdout, string json)
    {
        byte[] payload = Encoding.UTF8.GetBytes(json);
        if (payload.Length > 1_048_576)
        {
            payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                ok = false,
                error = "Response exceeded Chrome Native Messaging 1 MB limit."
            }));
        }
        byte[] lenBuf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, payload.Length);

        await stdout.WriteAsync(lenBuf);
        await stdout.WriteAsync(payload);
        await stdout.FlushAsync();
    }

    private static async Task<string> HandleRequestAsync(string requestJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(requestJson);
            var root = doc.RootElement;
            string action = root.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";

            return action switch
            {
                "ping" => JsonSerializer.Serialize(new
                {
                    ok = true,
                    version = "1.0.0",
                    appRunning = IsMainAppRunning()
                }),

                "getSettings" => GetSettingsResponse(),

                "checkPageSupport" => CheckPageSupport(root),

                "getFormats" => await GetFormatsAsync(root),

                "download" => await ForwardDownloadAsync(root),

                _ => JsonSerializer.Serialize(new { ok = false, error = $"Unknown action '{action}'" })
            };
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message });
        }
    }

    private static bool IsMainAppRunning()
    {
        try
        {
            return Process.GetProcessesByName("ShieldDM").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static string GetSettingsResponse()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, ".shielddm", "config.json"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ShieldDM", ".shielddm", "config.json")
        };

        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var r = doc.RootElement;
                return JsonSerializer.Serialize(new
                {
                    ok = true,
                    capturedExtensions = r.TryGetProperty("CapturedExtensions", out var ce) ? ce.GetString() : "",
                    excludedSites = r.TryGetProperty("ExcludedSites", out var es) ? es.GetString() : "",
                    minAutoCaptureSizeMb = r.TryGetProperty("MinAutoCaptureSizeMb", out var ms) ? ms.GetInt32() : 1
                });
            }
            catch
            {
                // Fallback to defaults
            }
        }

        return JsonSerializer.Serialize(new
        {
            ok = true,
            capturedExtensions = "3GP 7Z AAC AVI BIN BZ2 EXE FLV GZ IMG ISO M4A M4V MKV MOV MP3 MP4 MSI PDF RAR TAR WAV WMV ZIP",
            excludedSites = "localhost\n127.0.0.1\nintranet.local",
            minAutoCaptureSizeMb = 1
        });
    }

    private static readonly Regex SupportedVideoPageRegex = new(
        @"youtube\.com/(?:watch|shorts/|live/)|youtu\.be/|" +
        @"(?:x|twitter)\.com/[^/]+/status/\d+|" +
        @"(?:^|\.)tiktok\.com/(?:@[^/]+/(?:video|photo)/\d+|t/[A-Za-z0-9]+)|(?:vm|vt)\.tiktok\.com/|" +
        @"facebook\.com/(?:watch|reel|reels|share/[vr]|.*/videos)|fb\.watch/|" +
        @"instagram\.com/(?:p|reel|reels|tv)/[A-Za-z0-9_-]+|threads\.net/@[^/]+/post/[A-Za-z0-9_-]+|" +
        @"reddit\.com/r/[^/]+/comments/[A-Za-z0-9]+|v\.redd\.it/|" +
        @"vimeo\.com/\d+|dailymotion\.com/video/|dai\.ly/|" +
        @"twitch\.tv/(?:videos/\d+|[^/]+/clip/)|clips\.twitch\.tv/|" +
        @"kick\.com/[^/]+/videos/|rumble\.com/v[a-z0-9]+|streamable\.com/[a-z0-9]+|" +
        @"bilibili\.com/video/|b23\.tv/|douyin\.com/video/|xiaohongshu\.com/(?:explore|discovery/item)/|" +
        @"vk\.com/video|ok\.ru/video/|soundcloud\.com/[^/]+/[^/]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string CheckPageSupport(JsonElement root)
    {
        string url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
        {
            return JsonSerializer.Serialize(new { ok = true, supported = false });
        }

        bool supported = SupportedVideoPageRegex.IsMatch(url);
        return JsonSerializer.Serialize(new { ok = true, supported });
    }

    private static async Task<string> ForwardDownloadAsync(JsonElement root)
    {
        string url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp &&
             parsedUri.Scheme != Uri.UriSchemeHttps &&
             !parsedUri.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase)))
        {
            return JsonSerializer.Serialize(new { ok = false, error = "Invalid or unsupported URL scheme" });
        }

        var ipcPayload = JsonSerializer.Serialize(new
        {
            type = "extension_download",
            url,
            fileName = root.TryGetProperty("fileName", out var fn) ? fn.GetString() : null,
            referrer = root.TryGetProperty("referrer", out var rf) ? rf.GetString() : null,
            userAgent = root.TryGetProperty("userAgent", out var ua) ? ua.GetString() : null,
            cookies = root.TryGetProperty("cookies", out var ck) ? ck.GetString() : null,
            category = root.TryGetProperty("category", out var ct) ? ct.GetString() : null,
            formatId = root.TryGetProperty("formatId", out var fid) ? fid.GetString() : null,
            sizeBytes = root.TryGetProperty("sizeBytes", out var sb) && sb.ValueKind == JsonValueKind.Number ? sb.GetInt64() : 0L,
            isSubtitle = root.TryGetProperty("isSubtitle", out var sub) && sub.ValueKind == JsonValueKind.True,
            subLang = root.TryGetProperty("subLang", out var sl) ? sl.GetString() : null,
            showDialog = root.TryGetProperty("showDialog", out var sd) && sd.ValueKind == JsonValueKind.True,
            passwordHints = root.TryGetProperty("passwordHints", out var ph) && ph.ValueKind == JsonValueKind.Array
                ? ph.EnumerateArray().Select(x => x.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray()
                : Array.Empty<string>()
        });

        // Try connecting to running ShieldDM instance; if not running, launch it
        if (!await TrySendToPipeAsync(ipcPayload, timeoutMs: 800))
        {
            LaunchMainAppIfPresent();
            bool sent = false;
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(400);
                if (await TrySendToPipeAsync(ipcPayload, timeoutMs: 600))
                {
                    sent = true;
                    break;
                }
            }

            if (!sent)
            {
                return JsonSerializer.Serialize(new
                {
                    ok = false,
                    error = "ShieldDM desktop app is not running and could not be started automatically."
                });
            }
        }

        return JsonSerializer.Serialize(new { ok = true, queued = true });
    }

    private static async Task<string> GetFormatsAsync(JsonElement root)
    {
        string url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
        {
            return JsonSerializer.Serialize(new { ok = false, error = "Invalid or unsupported URL scheme" });
        }

        string? ytDlpPath = ResolveYtDlpPath();
        if (string.IsNullOrEmpty(ytDlpPath))
            return JsonSerializer.Serialize(new { ok = false, error = "yt-dlp.exe not found" });

        Process? proc = null;
        try
        {
            proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ytDlpPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                }
            };
            proc.StartInfo.ArgumentList.Add("-J");
            proc.StartInfo.ArgumentList.Add("--no-playlist");
            proc.StartInfo.ArgumentList.Add("--no-warnings");
            proc.StartInfo.ArgumentList.Add("--");
            proc.StartInfo.ArgumentList.Add(parsedUri.AbsoluteUri);

            proc.Start();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            await proc.WaitForExitAsync(cts.Token);
            string json = await outTask;
            await errTask;

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
                return JsonSerializer.Serialize(new { ok = false, error = "Failed to inspect video formats" });

            using var doc = JsonDocument.Parse(json);
            var info = doc.RootElement;
            string title = info.TryGetProperty("title", out var t) ? t.GetString() ?? "video" : "video";
            long durationSec = info.TryGetProperty("duration", out var dur) && dur.ValueKind == JsonValueKind.Number
                ? (long)dur.GetDouble() : 0;

            var items = new List<object>();

            // Find best audio size estimate
            long bestAudioBytes = 0;
            if (info.TryGetProperty("formats", out var formats) && formats.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in formats.EnumerateArray())
                {
                    string vcodec = f.TryGetProperty("vcodec", out var vc) ? vc.GetString() ?? "none" : "none";
                    string acodec = f.TryGetProperty("acodec", out var ac) ? ac.GetString() ?? "none" : "none";
                    if (vcodec == "none" && acodec != "none")
                    {
                        long sz = EstimateFormatBytes(f, durationSec);
                        if (sz > bestAudioBytes) bestAudioBytes = sz;
                    }
                }

                // Group best video format per height (1080, 720, 480, 360, 240, 144, 1440, 2160)
                var byHeight = new Dictionary<int, (string id, string label, string ext, long size)>();
                foreach (var f in formats.EnumerateArray())
                {
                    string vcodec = f.TryGetProperty("vcodec", out var vc) ? vc.GetString() ?? "none" : "none";
                    if (vcodec == "none") continue;

                    int height = f.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : 0;
                    if (height <= 0) continue;

                    string ext = f.TryGetProperty("ext", out var ex) ? ex.GetString() ?? "mp4" : "mp4";
                    string fid = f.TryGetProperty("format_id", out var fi) ? fi.GetString() ?? "" : "";
                    if (string.IsNullOrEmpty(fid)) continue;

                    string acodec = f.TryGetProperty("acodec", out var ac) ? ac.GetString() ?? "none" : "none";
                    long vBytes = EstimateFormatBytes(f, durationSec);
                    long totalBytes = (acodec == "none" && vBytes > 0) ? vBytes + bestAudioBytes : vBytes;

                    string qTag = height >= 2160 ? $"{height}p 4K" : height >= 720 ? $"{height}p HD" : $"{height}p";
                    string codecTag = vcodec.StartsWith("av01") ? " AV1" : vcodec.StartsWith("avc1") ? " H.264" : "";
                    string label = $"MP4 file, quality {qTag}{codecTag}";

                    // Prefer mp4 / avc1 over av01/webm for compatibility
                    bool isBetter = !byHeight.TryGetValue(height, out var prev);
                    if (!isBetter)
                    {
                        bool newIsMp4Avc = ext == "mp4" && vcodec.StartsWith("avc1");
                        bool prevIsMp4 = prev.ext == "mp4";
                        if (newIsMp4Avc || (ext == "mp4" && !prevIsMp4))
                            isBetter = true;
                    }

                    if (isBetter)
                        byHeight[height] = (fid, label, "mp4", totalBytes);
                }

                foreach (var kv in byHeight.OrderByDescending(k => k.Key))
                {
                    items.Add(new
                    {
                        id = kv.Value.id,
                        label = kv.Value.label,
                        ext = kv.Value.ext,
                        sizeBytes = kv.Value.size,
                        sizeDisplay = kv.Value.size > 0 ? FormatBytes(kv.Value.size) : "",
                        isSubtitle = false,
                        subLang = ""
                    });
                }
            }

            // Add Audio MP3 option
            items.Add(new
            {
                id = "audio",
                label = "MP3 Audio (Best Quality)",
                ext = "mp3",
                sizeBytes = bestAudioBytes,
                sizeDisplay = bestAudioBytes > 0 ? FormatBytes(bestAudioBytes) : "",
                isSubtitle = false,
                subLang = ""
            });

            // Add available subtitles (EN / VI)
            var subLangs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectSubLangs(info, "subtitles", subLangs);
            CollectSubLangs(info, "automatic_captions", subLangs);
            foreach (var lang in new[] { "en", "vi" }.Where(subLangs.Contains))
            {
                items.Add(new
                {
                    id = $"sub_{lang}",
                    label = $"SRT file, {lang.ToUpperInvariant()} subtitles",
                    ext = "srt",
                    sizeBytes = 0L,
                    sizeDisplay = "",
                    isSubtitle = true,
                    subLang = lang
                });
            }

            return JsonSerializer.Serialize(new { ok = true, title, items });
        }
        catch (OperationCanceledException)
        {
            try { proc?.Kill(entireProcessTree: true); } catch { }
            return JsonSerializer.Serialize(new { ok = false, error = "Timed out inspecting video formats" });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message });
        }
        finally
        {
            proc?.Dispose();
        }
    }

    private static void CollectSubLangs(JsonElement info, string prop, HashSet<string> langs)
    {
        if (info.TryGetProperty(prop, out var obj) && obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in obj.EnumerateObject())
                langs.Add(p.Name);
        }
    }

    private static long EstimateFormatBytes(JsonElement f, long durationSec)
    {
        if (f.TryGetProperty("filesize", out var fs) && fs.ValueKind == JsonValueKind.Number)
            return fs.GetInt64();
        if (f.TryGetProperty("filesize_approx", out var fsa) && fsa.ValueKind == JsonValueKind.Number)
            return fsa.GetInt64();
        if (durationSec > 0 && f.TryGetProperty("tbr", out var tbr) && tbr.ValueKind == JsonValueKind.Number)
            return (long)(tbr.GetDouble() * 1000.0 / 8.0 * durationSec);
        return 0;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.00} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB";
    }

    private static string? ResolveYtDlpPath()
    {
        string wingetLink = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WinGet", "Links", "yt-dlp.exe");
        if (File.Exists(wingetLink)) return wingetLink;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir.Trim(), "yt-dlp.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    private static async Task<bool> TrySendToPipeAsync(string payload, int timeoutMs)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            await client.ConnectAsync(timeoutMs);
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[] { payload }));
            await client.WriteAsync(bytes);
            await client.FlushAsync();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void LaunchMainAppIfPresent()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "ShieldDM.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ShieldDM", "bin", "Debug", "net8.0", "ShieldDM.exe")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ShieldDM", "bin", "Release", "net8.0", "ShieldDM.exe"))
        };

        foreach (var exe in candidates)
        {
            if (File.Exists(exe))
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
                    return;
                }
                catch
                {
                    // Try next candidate
                }
            }
        }
    }
}

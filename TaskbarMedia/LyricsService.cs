using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TaskbarMedia;

public readonly record struct LyricLine(TimeSpan Time, string Text);

/// <summary>
/// Fetches and caches time-synced LRC lyrics from LRCLIB (free, no API key required).
/// </summary>
internal static partial class LyricsService
{
    private static readonly string CacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskbarMedia", "lyrics");

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly Dictionary<string, IReadOnlyList<LyricLine>> MemCache = new(StringComparer.OrdinalIgnoreCase);
    private static int _startupPruned;

    static LyricsService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("TaskbarMedia/1.6");
    }

    public static async Task<IReadOnlyList<LyricLine>> GetAsync(string title, string artist, TimeSpan duration, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title)) return Array.Empty<LyricLine>();
        int durBucket = duration > TimeSpan.FromSeconds(5) ? (int)Math.Round(duration.TotalSeconds / 5.0) * 5 : 0;
        string key = $"v2|{artist.Trim()}|{title.Trim()}|{durBucket}";
        lock (MemCache)
        {
            if (MemCache.TryGetValue(key, out var cached)) return cached;
        }

        if (Interlocked.Exchange(ref _startupPruned, 1) == 0)
            _ = Task.Run(() => PruneDiskCache());

        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        string lrcPath = Path.Combine(CacheDir, hash + ".lrc");

        try
        {
            if (File.Exists(lrcPath))
            {
                File.SetLastWriteTimeUtc(lrcPath, DateTime.UtcNow);
                var parsed = ParseLrc(await File.ReadAllTextAsync(lrcPath, ct));
                Cache(key, parsed);
                return parsed;
            }
        }
        catch (Exception) { }

        string? synced = await FetchFromLrcLibAsync(title.Trim(), artist.Trim(), duration, ct);
        IReadOnlyList<LyricLine> result = string.IsNullOrWhiteSpace(synced) ? Array.Empty<LyricLine>() : ParseLrc(synced);

        if (result.Count > 0 && synced != null)
        {
            try
            {
                Directory.CreateDirectory(CacheDir);
                await File.WriteAllTextAsync(lrcPath, synced, ct);
                _ = Task.Run(() => PruneDiskCache());
            }
            catch (Exception) { }
        }

        Cache(key, result);
        return result;
    }

    private static void PruneDiskCache(int maxFiles = 150)
    {
        try
        {
            if (!Directory.Exists(CacheDir)) return;
            foreach (string legacy in Directory.EnumerateFiles(CacheDir, "*.none"))
            {
                try { File.Delete(legacy); } catch { }
            }

            var lrcFiles = new DirectoryInfo(CacheDir).GetFiles("*.lrc");
            if (lrcFiles.Length <= maxFiles) return;

            Array.Sort(lrcFiles, static (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            int toDelete = lrcFiles.Length - maxFiles;
            for (int i = 0; i < toDelete; i++)
            {
                try { lrcFiles[i].Delete(); } catch { }
            }
        }
        catch (Exception) { }
    }

    public static string? LineAt(IReadOnlyList<LyricLine> lines, TimeSpan pos)
    {
        if (lines.Count == 0) return null;
        string? current = null;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Time <= pos) current = lines[i].Text;
            else break;
        }
        return current;
    }

    private static void Cache(string key, IReadOnlyList<LyricLine> lines)
    {
        lock (MemCache)
        {
            if (MemCache.Count > 40) MemCache.Clear();
            MemCache[key] = lines;
        }
    }

    private static async Task<string?> FetchFromLrcLibAsync(string title, string artist, TimeSpan duration, CancellationToken ct)
    {
        try
        {
            string? exact = await TryGetExactAsync(title, artist, duration, ct);
            if (!string.IsNullOrWhiteSpace(exact)) return exact;

            string cleaned = CleanTitleNoiseRegex().Replace(title, "").Trim();
            if (cleaned.Length > 1 && !string.Equals(cleaned, title, StringComparison.Ordinal))
            {
                exact = await TryGetExactAsync(cleaned, artist, duration, ct);
                if (!string.IsNullOrWhiteSpace(exact)) return exact;
            }
            else
            {
                cleaned = title;
            }

            string q = string.IsNullOrEmpty(artist) ? cleaned : $"{artist} {cleaned}";
            using var searchResp = await Http.GetAsync($"https://lrclib.net/api/search?q={Uri.EscapeDataString(q)}", ct);
            if (!searchResp.IsSuccessStatusCode) return null;
            using var arrDoc = JsonDocument.Parse(await searchResp.Content.ReadAsStringAsync(ct));
            if (arrDoc.RootElement.ValueKind != JsonValueKind.Array) return null;

            bool hasDuration = duration > TimeSpan.FromSeconds(10);
            double targetSec = duration.TotalSeconds;
            string? bestText = null;
            double bestDiff = double.MaxValue;

            foreach (var item in arrDoc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("syncedLyrics", out var s) || s.ValueKind != JsonValueKind.String) continue;
                string? text = s.GetString();
                if (string.IsNullOrWhiteSpace(text)) continue;

                if (!hasDuration) return text;

                double candDur = item.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number
                    ? d.GetDouble() : -1;
                double diff = candDur > 0 ? Math.Abs(candDur - targetSec) : double.MaxValue;
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestText = text;
                }
            }

            if (bestText != null && (!hasDuration || bestDiff <= 15.0))
                return bestText;
        }
        catch (Exception) { }
        return null;
    }

    private static async Task<string?> TryGetExactAsync(string title, string artist, TimeSpan duration, CancellationToken ct)
    {
        string url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
        if (duration > TimeSpan.FromSeconds(5))
            url += $"&duration={(int)Math.Round(duration.TotalSeconds)}";

        using var resp = await Http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (doc.RootElement.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String)
            return s.GetString();
        return null;
    }

    [GeneratedRegex(@"\[(\d+):(\d+(?:\.\d+)?)\]")]
    private static partial Regex LrcTimestampRegex();

    [GeneratedRegex(@"\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex LrcOffsetRegex();

    [GeneratedRegex(@"\s*[\(\[](?:official\s*(?:music\s*)?(?:video|audio|lyric\s*video)|lyrics?|audio|hd|4k|hq|mv|visualizer)[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex CleanTitleNoiseRegex();

    private static List<LyricLine> ParseLrc(string raw)
    {
        var list = new List<LyricLine>();
        TimeSpan offset = TimeSpan.Zero;

        foreach (var rawLine in raw.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;

            var offsetMatch = LrcOffsetRegex().Match(line);
            if (offsetMatch.Success && int.TryParse(offsetMatch.Groups[1].Value, out int offsetMs))
            {
                offset = TimeSpan.FromMilliseconds(-offsetMs);
                continue;
            }

            var matches = LrcTimestampRegex().Matches(line);
            if (matches.Count == 0) continue;

            var last = matches[^1];
            string text = line[(last.Index + last.Length)..].Trim();
            if (text.Length == 0) continue;

            foreach (Match m in matches)
            {
                if (!int.TryParse(m.Groups[1].Value, out int min)) continue;
                if (!double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec)) continue;
                var ts = TimeSpan.FromMinutes(min) + TimeSpan.FromSeconds(sec) + offset;
                if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
                list.Add(new LyricLine(ts, text));
            }
        }
        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        return list;
    }
}

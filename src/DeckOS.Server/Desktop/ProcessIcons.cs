using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace DeckOS.Server.Desktop;

/// <summary>
/// Programların kendi ikonları, PNG olarak: GET /api/processes/icon/{key}.
///  - Normal programlar: exe'nin içindeki ikon, 64 px (yoksa Windows'un genel exe ikonu).
///  - Mağaza (UWP/MSIX) uygulamaları: ikon exe'de değil paketin içinde; AppxManifest'teki logo dosyası verilir.
/// Her ikon bir kez çıkarılır, sonra bellekten verilir.
/// </summary>
public sealed partial class ProcessIcons(ProcessMonitor monitor, ILogger<ProcessIcons> logger)
{
    private const int Size = 64;

    private readonly ConcurrentDictionary<string, byte[]?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public byte[]? Get(string key)
    {
        if (monitor.PathOf(key) is not { } path)
        {
            return null;
        }

        return _cache.GetOrAdd(path, Extract);
    }

    private byte[]? Extract(string path)
    {
        try
        {
            return PackageLogo(path) ?? ExeIcon(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException or System.Xml.XmlException)
        {
            logger.LogDebug("İkon çıkarılamadı {Path}: {Message}", path, ex.Message);
            return null;
        }
    }

    internal static byte[]? ExeIcon(string path, int index = 0)
    {
        var handles = new IntPtr[1];
        var ids = new int[1];
        var count = PrivateExtractIconsW(path, index, Size, Size, handles, ids, 1, 0);
        if (count > 0 && count != uint.MaxValue && handles[0] != IntPtr.Zero)
        {
            try
            {
                using var icon = System.Drawing.Icon.FromHandle(handles[0]);
                return Png(icon);
            }
            finally
            {
                DestroyIcon(handles[0]);
            }
        }

        // İkonu olmayan exe: Windows'un gösterdiği genel ikon.
        using var associated = System.Drawing.Icon.ExtractAssociatedIcon(path);
        return associated is null ? null : Png(associated);
    }

    private static byte[] Png(System.Drawing.Icon icon)
    {
        using var bitmap = icon.ToBitmap();
        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    /// <summary>WindowsApps\Paket\...\uygulama.exe → paketin AppxManifest.xml'indeki kare logo (en uygun boyut).</summary>
    private static byte[]? PackageLogo(string path)
    {
        if (PackageInfo.Find(path) is not { } package)
        {
            return null;
        }

        var doc = XDocument.Load(package.Manifest);
        var exe = Path.GetRelativePath(package.Dir, path);
        // Önce bu exe'ye ait uygulamanın logosu, yoksa ilk uygulamanınki, yoksa paket logosu.
        var apps = doc.Descendants().Where(e => e.Name.LocalName == "Application").ToList();
        var app = apps.FirstOrDefault(a => string.Equals((string?)a.Attribute("Executable"), exe, StringComparison.OrdinalIgnoreCase)) ?? apps.FirstOrDefault();
        var visual = app?.Descendants().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
        var logo = (string?)visual?.Attribute("Square44x44Logo") ?? (string?)visual?.Attribute("Square150x150Logo")
                   ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Logo")?.Value;
        if (string.IsNullOrWhiteSpace(logo))
        {
            return null;
        }

        var full = Path.Combine(package.Dir, logo.Replace('/', '\\'));
        var folder = Path.GetDirectoryName(full);
        if (folder is null || !Directory.Exists(folder))
        {
            return null;
        }

        // Logo.png aslında yok; Logo.targetsize-48.png, Logo.scale-200.png gibi çeşitleri var.
        var stem = Path.GetFileNameWithoutExtension(full);
        var best = Directory.GetFiles(folder, stem + "*" + Path.GetExtension(full))
            .Select(f => (File: f, Score: Score(Path.GetFileName(f))))
            .OrderByDescending(x => x.Score)
            .FirstOrDefault();
        return best.File is null ? null : File.ReadAllBytes(best.File);
    }

    /// <summary>Tercih: zeminsiz (unplated) ve ~64 px; açık tema / yüksek kontrast çeşitleri en sona.</summary>
    private static int Score(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.Contains("contrast-") || lower.Contains("lightunplated") || lower.Contains("_light"))
        {
            return -1000;
        }

        var score = 0;
        if (lower.Contains("altform-unplated"))
        {
            score += 200;
        }

        var size = Number(lower, "targetsize-");
        if (size > 0)
        {
            score += 100 - Math.Abs(size - Size);
        }
        else if (Number(lower, "scale-") is var scale and > 0)
        {
            score += 50 - Math.Abs(scale - 150) / 5;
        }

        return score;
    }

    private static int Number(string name, string prefix)
    {
        var at = name.IndexOf(prefix, StringComparison.Ordinal);
        if (at < 0)
        {
            return 0;
        }

        var start = at + prefix.Length;
        var end = start;
        while (end < name.Length && char.IsAsciiDigit(name[end]))
        {
            end++;
        }

        return int.TryParse(name.AsSpan(start, end - start), out var n) ? n : 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, [Out] IntPtr[] icons, [Out] int[] ids, uint count, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}

/// <summary>Mağaza (MSIX/UWP) uygulamasının paketi: klasörü, AppxManifest.xml'i ve görünen adı.</summary>
/// <param name="Folder">WindowsApps altındaki klasör adı = paketin tam adı (ör. Microsoft.WindowsCalculator_11.2_x64__8wekyb3d8bbwe).</param>
internal readonly record struct PackageInfo(string Folder, string Dir, string Manifest, string? DisplayName)
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PackageInfo?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static PackageInfo? Find(string exePath)
    {
        var marker = exePath.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
        {
            return null;
        }

        var rest = exePath.AsSpan(marker + 13);
        var slash = rest.IndexOf('\\');
        if (slash <= 0)
        {
            return null;
        }

        var dir = exePath[..(marker + 13 + slash)];
        return Cache.GetOrAdd(dir, Load);
    }

    private static PackageInfo? Load(string dir)
    {
        var manifest = Path.Combine(dir, "AppxManifest.xml");
        if (!File.Exists(manifest))
        {
            return null;
        }

        var folder = Path.GetFileName(dir);
        string? display = null;
        try
        {
            var doc = XDocument.Load(manifest);
            var identity = (string?)doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Identity")?.Attribute("Name");
            var raw = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Properties")?
                .Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value?.Trim();
            display = Resolve(raw, folder, identity);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
        }

        return new PackageInfo(folder, dir, manifest, display);
    }

    /// <summary>"ms-resource:AppName" gibi adlar paketin dil dosyasından okunur.</summary>
    private static string? Resolve(string? raw, string folder, string? identity)
    {
        if (string.IsNullOrEmpty(raw) || !raw.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrEmpty(raw) ? null : raw;
        }

        var key = raw["ms-resource:".Length..];
        var uri = key.StartsWith("//", StringComparison.Ordinal) ? "ms-resource:" + key
            : key.StartsWith('/') ? $"ms-resource://{identity}{key}"
            : $"ms-resource://{identity}/Resources/{key}";
        var buffer = new System.Text.StringBuilder(256);
        return SHLoadIndirectString($"@{{{folder}?{uri}}}", buffer, buffer.Capacity, IntPtr.Zero) == 0 && buffer.Length > 0
            ? buffer.ToString()
            : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, System.Text.StringBuilder output, int size, IntPtr reserved);
}

public static class ProcessEndpoints
{
    private static readonly ConcurrentDictionary<string, byte[]?> MixerIcons = new(StringComparer.OrdinalIgnoreCase);

    public static IEndpointRouteBuilder MapProcessEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/processes/icon/{key}", (string key, ProcessIcons icons, HttpContext context) =>
        {
            if (icons.Get(key) is not { } png)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.Bytes(png, "image/png");
        });

        // Ses karıştırıcıdaki programın ikonu (app: işlem adı, ör. "chrome").
        app.MapGet("/api/mixer/icon/{name}", (string name, DeckOS.Audio.AudioService audio, HttpContext context) =>
        {
            if (audio.AppPath(name) is not { } path || MixerIcons.GetOrAdd(path, p => ProcessIcons.ExeIcon(p)) is not { } png)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.Bytes(png, "image/png");
        });
        return app;
    }
}

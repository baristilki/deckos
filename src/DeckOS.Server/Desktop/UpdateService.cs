using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeckOS.Core.Hardware;
using DeckOS.Core.Settings;

namespace DeckOS.Server.Desktop;

/// <summary>config/settings.json → "update".</summary>
public sealed class UpdateOptions
{
    /// <summary>GitHub'da yeni sürüm var mı diye düzenli bak.</summary>
    public bool Check { get; set; } = true;

    /// <summary>Yeni sürüm bulununca kendiliğinden indir ve kur (yalnız kurulu sürümde).</summary>
    public bool AutoInstall { get; set; } = true;

    public string Repository { get; set; } = "baristilki/deckos";

    public int IntervalHours { get; set; } = 6;
}

/// <summary>GitHub'daki bir sürüm: "Güncellemeler" sekmesindeki yenilikler listesi.</summary>
public sealed record ReleaseNote(string Version, string Title, string Body, long PublishedAt, string Url, bool IsNew);

/// <param name="Mode">installer: kurulum indirilip sessiz kurulur. source: kaynaktan çalışıyor, git pull + derleme. none: güncellenemez.</param>
public sealed record UpdateStatus(
    string Current,
    string? Latest,
    bool Available,
    bool CanInstall,
    string State,
    string? Error,
    string? ReleaseUrl,
    long CheckedAt,
    string Mode,
    IReadOnlyList<ReleaseNote> Notes);

/// <summary>
/// GitHub Releases üzerinden güncelleme. Kurulu sürümde son sürümün DeckOS-Setup-*.exe dosyası indirilir, GitHub'ın
/// verdiği SHA-256 özetiyle doğrulanır ve sessiz kurulur; kurulum sunucuyu yeniden başlatır.
/// Kaynaktan çalışırken (git deposu) güncelleme = git pull + derleme + yeniden açılış; kendiliğinden yapılmaz.
/// </summary>
public sealed partial class UpdateService(
    ServerInfo info,
    ISettingsStore settings,
    SystemPower power,
    AppPaths paths,
    IHostApplicationLifetime lifetime,
    ILogger<UpdateService> logger) : BackgroundService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly string? RepoRoot = FindRepoRoot();
    private static readonly string Mode = Installed() ? "installer" : RepoRoot is not null ? "source" : "none";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Asset? _asset;
    private string? _notified;

    private UpdateStatus _status = new(info.Version, null, false, Mode != "none", "idle", null, null, 0, Mode, []);

    private sealed record Asset(string Name, string Url, long Size, string? Sha256);

    public UpdateStatus Status => _status;

    /// <summary>Yeni sürüm ilk bulunduğunda (tepsi bildirimi için).</summary>
    public event Action<UpdateStatus>? Found;

    /// <summary>Kendiliğinden kurulabilir mi: yalnız kurulu sürüm (kaynaktan çalışan elle güncellenir).</summary>
    public bool AutoInstallable => Mode == "installer";

    /// <summary>Kurulu sürüm: Program Files altında.</summary>
    internal static bool Installed()
    {
        var dir = AppContext.BaseDirectory;
        return dir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)
               || dir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>exe'den yukarı doğru .git ve src\DeckOS.Server olan klasör.</summary>
    private static string? FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) && Directory.Exists(Path.Combine(dir.FullName, "src", "DeckOS.Server")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Açılışta ağ ve diğer modüller otursun.
            await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var options = settings.Get<UpdateOptions>("update");
                if (options.Check)
                {
                    await CheckAsync(stoppingToken);
                    if (_status.Available && AutoInstallable && options.AutoInstall)
                    {
                        await InstallAsync(stoppingToken);
                    }
                }

                await Task.Delay(TimeSpan.FromHours(Math.Clamp(options.IntervalHours, 1, 48)), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task<UpdateStatus> CheckAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var options = settings.Get<UpdateOptions>("update");
            _status = _status with { State = "checking", Error = null };
            using var response = await Http.GetAsync($"https://api.github.com/repos/{options.Repository}/releases?per_page=20", ct);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

            var notes = new List<ReleaseNote>();
            JsonElement? latestRelease = null;
            foreach (var r in doc.RootElement.EnumerateArray())
            {
                if (r.GetProperty("draft").GetBoolean() || r.GetProperty("prerelease").GetBoolean())
                {
                    continue;
                }

                latestRelease ??= r;
                var version = (r.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V');
                var published = r.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String
                    ? p.GetDateTimeOffset().ToUnixTimeMilliseconds()
                    : 0;
                var title = r.GetProperty("name").GetString();
                notes.Add(new ReleaseNote(version, string.IsNullOrWhiteSpace(title) ? version : title,
                    r.GetProperty("body").GetString() ?? "", published, r.GetProperty("html_url").GetString() ?? "",
                    Newer(version, info.Version)));
            }

            if (latestRelease is not { } root)
            {
                throw new InvalidOperationException("Yayınlanmış sürüm yok");
            }

            var latest = (root.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V');
            _asset = null;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                if (SetupName().IsMatch(name))
                {
                    var digest = a.TryGetProperty("digest", out var d) ? d.GetString() : null;
                    _asset = new Asset(name, a.GetProperty("browser_download_url").GetString() ?? "", a.GetProperty("size").GetInt64(),
                        digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : null);
                    break;
                }
            }

            // Kaynaktan çalışırken kurulum dosyası gerekmez (derlenir).
            var available = Newer(latest, info.Version) && (_asset is not null || Mode == "source");
            _status = new UpdateStatus(info.Version, latest, available, Mode != "none", "idle", null,
                root.GetProperty("html_url").GetString(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Mode, notes);
            if (available && _notified != latest)
            {
                _notified = latest;
                logger.LogInformation("Yeni sürüm var: {Latest} (şu an {Current})", latest, info.Version);
                Found?.Invoke(_status);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or TaskCanceledException
                                       or InvalidOperationException or FormatException)
        {
            _status = _status with { State = "idle", Error = "GitHub'a ulaşılamadı", CheckedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            logger.LogDebug("Güncelleme denetimi başarısız: {Message}", ex.Message);
        }
        finally
        {
            _gate.Release();
        }

        return _status;
    }

    /// <summary>Güncellemeyi başlatır ve sunucuyu kapatır; yeni sürüm kendiliğinden açılır. Hata metni ya da null.</summary>
    public async Task<string?> InstallAsync(CancellationToken ct = default)
    {
        if (Mode == "none")
        {
            return "Bu kopya kendini güncelleyemiyor: kurulumu GitHub'dan indirin";
        }

        if (!_status.Available)
        {
            return "Yeni sürüm yok";
        }

        if (Mode == "source")
        {
            return StartSourceUpdate();
        }

        if (_asset is not { } asset)
        {
            return "Sürümde kurulum dosyası yok";
        }

        await _gate.WaitAsync(ct);
        try
        {
            var uri = new Uri(asset.Url);
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            {
                return "Beklenmeyen indirme adresi";
            }

            _status = _status with { State = "downloading", Error = null };
            logger.LogInformation("Güncelleme indiriliyor: {Name}", asset.Name);
            var dir = Path.Combine(Path.GetTempPath(), "DeckOS-Update");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, asset.Name);
            await using (var source = await Http.GetStreamAsync(uri, ct))
            await using (var target = File.Create(file))
            {
                await source.CopyToAsync(target, ct);
            }

            await using (var check = File.OpenRead(file))
            {
                if (check.Length != asset.Size)
                {
                    return Fail("İndirilen dosyanın boyutu tutmuyor");
                }

                if (asset.Sha256 is { } expected)
                {
                    var actual = Convert.ToHexString(await SHA256.HashDataAsync(check, ct));
                    if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    {
                        return Fail("İndirilen dosyanın SHA-256 özeti tutmuyor");
                    }
                }
            }

            _status = _status with { State = "installing" };
            logger.LogInformation("Güncelleme kuruluyor: {Latest}. Sunucu kapanıyor, kurulum yeniden açacak.", _status.Latest);
            // Kurulum, biz düzgün kapandıktan sonra başlasın (fanlar BIOS'a bırakılır). Durdurulan üretici
            // programları geri açılmaz: yeni sürüm açılınca yine durduracaktı.
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = $"/c ping -n 6 127.0.0.1 >nul & \"{file}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
                UseShellExecute = false,
                CreateNoWindow = true,
            })?.Dispose();
            power.MarkUpdating();
            lifetime.StopApplication();
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or System.ComponentModel.Win32Exception or TaskCanceledException)
        {
            return Fail("Güncelleme indirilemedi: " + ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Kaynaktan çalışan sürüm: sunucu kapanınca git pull (yalnız ileri sarma) + dotnet build, sonra aynı exe yeniden
    /// açılır. Çekme ya da derleme başarısız olursa eski sürüm açılır; ayrıntı logs\update.log'da.
    /// </summary>
    private string? StartSourceUpdate()
    {
        var exe = Environment.ProcessPath;
        if (RepoRoot is not { } root || string.IsNullOrEmpty(exe))
        {
            return "Kaynak klasörü bulunamadı";
        }

        var configuration = AppContext.BaseDirectory.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var script = $$"""
            [Console]::OutputEncoding = [Text.Encoding]::UTF8
            $log = {{Q(Path.Combine(paths.LogDir, "update.log"))}}
            function L($m) { Add-Content -Path $log -Encoding UTF8 -Value ('{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $m) }
            Wait-Process -Id {{Environment.ProcessId}} -Timeout 90 -ErrorAction SilentlyContinue
            L {{Q($"Kaynaktan güncelleme: {info.Version} -> {_status.Latest}")}}
            $out = & git -c safe.directory=* -C {{Q(root)}} pull --ff-only 2>&1 | ForEach-Object { "$_" } | Out-String
            L ('git pull (' + $LASTEXITCODE + '): ' + $out.Trim())
            $out = & dotnet build {{Q(Path.Combine(root, "src", "DeckOS.Server"))}} -c {{configuration}} -nologo -v q 2>&1 | ForEach-Object { "$_" } | Out-String
            L ('dotnet build (' + $LASTEXITCODE + '): ' + ((($out.Trim() -split "`n") | Select-Object -Last 4) -join ' | '))
            Start-Process -FilePath {{Q(exe)}} -WorkingDirectory {{Q(Path.GetDirectoryName(exe)!)}}
            L 'DeckOS yeniden açıldı'
            """;
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "DeckOS-Update");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "source-update.ps1");
            File.WriteAllText(file, script, new UTF8Encoding(true));
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{file}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return Fail("Güncelleme başlatılamadı: " + ex.Message);
        }

        _status = _status with { State = "installing", Error = null };
        logger.LogInformation("Kaynaktan güncelleme: sunucu kapanıyor, git pull + derleme sonrası yeniden açılacak");
        power.MarkUpdating();
        lifetime.StopApplication();
        return null;
    }

    private string Fail(string error)
    {
        logger.LogWarning("Güncelleme: {Error}", error);
        _status = _status with { State = "idle", Error = error };
        return error;
    }

    internal static bool Newer(string latest, string current) =>
        Version.TryParse(Clean(latest), out var l) && Version.TryParse(Clean(current), out var c) && l > c;

    private static string Clean(string v) => Regex.Match(v, @"^\d+(\.\d+){1,3}").Value;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DeckOS-Updater", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    [GeneratedRegex(@"^DeckOS-Setup-[\d.]+\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex SetupName();
}

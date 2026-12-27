using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Zwmenu.Overlay;

namespace Zwmenu.Services;

public enum UpdateKind
{
    Setup,
    Patch
}

public sealed class UpdateOffer
{
    public required Version Version { get; init; }
    public required string Url { get; init; }
    public required long Size { get; init; }
    public required UpdateKind Kind { get; init; }
    public string? SetupUrl { get; init; }
    public long SetupSize { get; init; }
}

/// <summary>
/// Обновление с GitHub. Заплатка: любой набор файлов по манифесту с sha256.
/// Список файлов не зашит: что изменилось в релизе, то и приедет.
/// </summary>
public static class AppUpdate
{
    public const string AssetName = "Zwmenu-Setup.exe";
    // Новое имя: старые клиенты с белым списком файлов не видят эту заплатку и берут установщик.
    public const string PatchName = "Zwmenu-Delta.zip";
    public const string ManifestName = "Zwmenu.manifest.json";
    public const string PatchIndexName = "Zwmenu.patch.json";
    static readonly Version PatchFloor = new(1, 3, 74);
    const string LatestUrl = "https://api.github.com/repos/Z-oobastik-s/Zwmenu/releases/latest";
    const long PatchMaxBytes = 40_000_000;
    const long PatchMaxUncompressed = 200_000_000;

    static readonly HttpClient Http = CreateClient();
    static int _checking;
    static int _manual;
    static int _stopped;

    public static Version Current
    {
        get
        {
            Version best = new(0, 0, 0, 0);
            try
            {
                var version = typeof(AppUpdate).Assembly.GetName().Version;
                if (version != null)
                    best = Newer(best, Normalize(version));
            }
            catch { /* сборка без версии */ }

            try
            {
                string path = typeof(AppUpdate).Assembly.Location;
                if (path.Length > 0)
                {
                    var info = FileVersionInfo.GetVersionInfo(path);
                    if (TryParseVersion(info.FileVersion ?? "", out var file))
                        best = Newer(best, file);
                    if (TryParseVersion(info.ProductVersion ?? "", out var product))
                        best = Newer(best, product);
                }
            }
            catch { /* файл версии недоступен */ }

            return best;
        }
    }

    public static void Stop() => Volatile.Write(ref _stopped, 1);

    public static void CheckSoon(bool manual)
    {
        if (Volatile.Read(ref _stopped) != 0)
            return;
        if (manual)
            Volatile.Write(ref _manual, 1);
        if (Interlocked.CompareExchange(ref _checking, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            UpdateOffer? offer = null;
            var failed = false;
            try
            {
                offer = await LookAsync().ConfigureAwait(false);
            }
            catch
            {
                failed = true;
            }
            finally
            {
                Interlocked.Exchange(ref _checking, 0);
            }

            var found = offer;
            var broken = failed;
            var asManual = Interlocked.Exchange(ref _manual, 0) == 1;
            var app = Application.Current;
            if (Volatile.Read(ref _stopped) != 0 || app == null || app.Dispatcher.HasShutdownStarted)
                return;
            _ = app.Dispatcher.BeginInvoke(() =>
            {
                if (Volatile.Read(ref _stopped) != 0)
                    return;
                if (found != null && ShouldOffer(found.Version, Current, Skipped(), asManual))
                {
                    UpdateWindow.ShowOffer(found, asManual);
                    return;
                }

                if (!asManual || UpdateWindow.IsBusy)
                    return;

                UpdateWindow.ShowNote(broken
                    ? "Не удалось проверить обновление. Нет связи с GitHub."
                    : "Уже стоит последняя версия.");
            });
        });
    }

    public static string? BusyWork()
    {
        try
        {
            if (EdgeShareService.Shared.Transferring)
                return "Идёт передача файлов. Дождись её и нажми «Поставить» ещё раз.";
        }
        catch { /* связь уже закрыта */ }

        try
        {
            if (ScreenClipRecorder.AnyActive)
                return "Идёт запись экрана. Дождись её и нажми «Поставить» ещё раз.";
        }
        catch { /* запись уже кончилась */ }

        try
        {
            if (VoiceRecService.Shared.State is VoiceRecState.Recording or VoiceRecState.Paused or VoiceRecState.Saving)
                return "Идёт запись голоса. Дождись её и нажми «Поставить» ещё раз.";
        }
        catch { /* запись уже кончилась */ }

        return null;
    }

    public static bool IsTrusted(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            return false;
        string path = uri.AbsolutePath;
        if (!path.StartsWith("/Z-oobastik-s/Zwmenu/releases/download/", StringComparison.OrdinalIgnoreCase))
            return false;
        return path.EndsWith("/" + AssetName, StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/" + PatchName, StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/" + ManifestName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool ShouldOffer(Version latest, Version current, Version? skipped, bool manual)
    {
        if (latest <= current)
            return false;
        if (manual)
            return true;
        return skipped == null || skipped != latest;
    }

    public static bool TryParseVersion(string text, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(text))
            return false;

        text = text.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
            text = text[1..];
        var dash = text.IndexOf('-');
        if (dash >= 0)
            text = text[..dash];
        if (!Version.TryParse(text, out var parsed))
            return false;

        version = Normalize(parsed);
        return true;
    }

    public static bool TryParseLatest(string json, out UpdateOffer offer)
    {
        offer = null!;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("tag_name", out var tagNode))
                return false;
            if (!TryParseVersion(tagNode.GetString() ?? "", out var version))
                return false;
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return false;

            UpdateOffer? setup = null;
            UpdateOffer? patch = null;
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameNode) ? nameNode.GetString() : null;
                UpdateKind kind;
                if (string.Equals(name, AssetName, StringComparison.OrdinalIgnoreCase))
                    kind = UpdateKind.Setup;
                else if (string.Equals(name, PatchName, StringComparison.OrdinalIgnoreCase))
                    kind = UpdateKind.Patch;
                else
                    continue;
                var url = asset.TryGetProperty("browser_download_url", out var urlNode) ? urlNode.GetString() : null;
                if (string.IsNullOrWhiteSpace(url) || !IsTrusted(url))
                    return false;
                long size = 0;
                if (asset.TryGetProperty("size", out var sizeNode) && sizeNode.TryGetInt64(out var parsed))
                    size = parsed;
                var found = new UpdateOffer { Version = version, Url = url, Size = size, Kind = kind };
                if (kind == UpdateKind.Patch)
                    patch = found;
                else
                    setup = found;
            }

            if (patch != null && Current >= PatchFloor && patch.Size > 0 && patch.Size < PatchMaxBytes)
            {
                offer = setup == null
                    ? patch
                    : new UpdateOffer
                    {
                        Version = patch.Version,
                        Url = patch.Url,
                        Size = patch.Size,
                        Kind = patch.Kind,
                        SetupUrl = setup.Url,
                        SetupSize = setup.Size
                    };
                return true;
            }

            if (setup != null)
            {
                offer = setup;
                return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    public static async Task DownloadAsync(UpdateOffer offer, IProgress<(long Got, long Total)> progress, CancellationToken cancel)
    {
        if (!IsTrusted(offer.Url))
            throw new InvalidDataException("url");

        DiskSweep.KeepOnly(offer.Version);
        var finalPath = AssetPath(offer);
        if (Ready(finalPath, offer))
        {
            progress.Report((Math.Max(offer.Size, 1), Math.Max(offer.Size, 1)));
            return;
        }

        var partial = finalPath + ".part";
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await DownloadOnce(offer, partial, finalPath, progress, cancel).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                last = new IOException("stall");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                last = ex;
            }
            catch (Exception ex)
            {
                last = ex;
            }

            await Task.Delay(700, cancel).ConfigureAwait(false);
        }

        throw last ?? new IOException("download");
    }

    /// <summary>
    /// Заплатка везёт только файлы последнего релиза. Если на диске не хватает другого файла, нужен полный установщик.
    /// </summary>
    public static async Task<UpdateOffer> FitAsync(UpdateOffer offer, IProgress<(long Got, long Total)> progress, CancellationToken cancel)
    {
        if (offer.Kind != UpdateKind.Patch)
            return offer;
        if (string.IsNullOrWhiteSpace(offer.SetupUrl) || offer.SetupSize <= 0 || !IsTrusted(offer.SetupUrl))
            return offer;

        bool covers;
        try
        {
            covers = await PatchCoversInstallAsync(offer, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return offer;
        }

        if (covers)
            return offer;

        var setup = new UpdateOffer
        {
            Version = offer.Version,
            Url = offer.SetupUrl,
            Size = offer.SetupSize,
            Kind = UpdateKind.Setup,
            SetupUrl = offer.SetupUrl,
            SetupSize = offer.SetupSize
        };
        await DownloadAsync(setup, progress, cancel).ConfigureAwait(false);
        return setup;
    }

    public static void Start(UpdateOffer offer)
    {
        if (offer.Kind == UpdateKind.Patch)
            StartPatch(offer.Version);
        else
            StartInstaller(offer.Version);
    }

    public static void StartInstaller(Version version)
    {
        var path = SetupPath(version);
        if (path.Contains('"'))
            throw new InvalidOperationException("path");
        Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/c ping 127.0.0.1 -n 4 >nul & start \"\" \"" + path + "\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }

    static void StartPatch(Version version)
    {
        var zipPath = PatchPath(version);
        var install = Path.GetDirectoryName(Environment.ProcessPath);
        if (string.IsNullOrEmpty(install))
            install = Path.GetDirectoryName(typeof(AppUpdate).Assembly.Location);
        if (string.IsNullOrEmpty(install) || install.Contains('"') || zipPath.Contains('"'))
            throw new InvalidOperationException("path");

        var stage = Path.Combine(Path.GetTempPath(), "zwmenu-patch-" + version);
        if (Directory.Exists(stage))
            Directory.Delete(stage, true);
        Directory.CreateDirectory(stage);

        var files = ReadPatchIndex(zipPath);
        ExtractPatch(zipPath, stage, files);
        VerifyStage(stage, files);
        if (!File.Exists(Path.Combine(stage, "Zwmenu.exe")) || !File.Exists(Path.Combine(stage, "Zwmenu.dll")))
            throw new InvalidDataException("zip");
        if (files.Any(f => string.Equals(f.Path, "ZwmenuEditor.exe", StringComparison.OrdinalIgnoreCase))
            && !File.Exists(Path.Combine(stage, "ZwmenuEditor.exe")))
            throw new InvalidDataException("zip");

        WriteApplyScript(stage, install);
    }

    static List<PatchFile> ReadPatchIndex(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var index = zip.GetEntry(PatchIndexName)
            ?? zip.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName.Replace('\\', '/').Trim('/'), PatchIndexName, StringComparison.OrdinalIgnoreCase));
        if (index == null)
            throw new InvalidDataException("index");

        using var stream = index.Open();
        using var doc = JsonDocument.Parse(stream);
        if (!doc.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("index");

        var list = new List<PatchFile>();
        foreach (var item in files.EnumerateArray())
        {
            string path = item.TryGetProperty("path", out var pathNode) ? pathNode.GetString() ?? "" : "";
            string hash = item.TryGetProperty("sha256", out var hashNode) ? hashNode.GetString() ?? "" : "";
            long size = 0;
            if (item.TryGetProperty("size", out var sizeNode) && sizeNode.TryGetInt64(out var parsed))
                size = parsed;
            path = NormalizeEntry(path);
            if (!IsSafeRelPath(path))
                throw new InvalidDataException("path");
            if (hash.Length != 64 || !IsHex64(hash))
                throw new InvalidDataException("hash");
            if (size <= 0)
                throw new InvalidDataException("size");
            list.Add(new PatchFile(path, hash.ToLowerInvariant(), size));
        }

        if (list.Count == 0)
            throw new InvalidDataException("empty");
        if (list.Count > 4000)
            throw new InvalidDataException("many");
        if (list.Sum(f => f.Size) > PatchMaxUncompressed)
            throw new InvalidDataException("huge");
        return list;
    }

    static void ExtractPatch(string zipPath, string stage, List<PatchFile> files)
    {
        var want = new HashSet<string>(files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            string name = NormalizeEntry(entry.FullName);
            if (name.Length == 0 || entry.Length == 0)
                continue;
            if (string.Equals(name, PatchIndexName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!IsSafeRelPath(name))
                throw new InvalidDataException("zip");
            if (!want.Contains(name))
                throw new InvalidDataException("zip");

            string dest = Path.Combine(stage, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, true);
        }
    }

    static void VerifyStage(string stage, List<PatchFile> files)
    {
        foreach (var file in files)
        {
            string path = Path.Combine(stage, file.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
                throw new InvalidDataException("missing");
            var info = new FileInfo(path);
            if (info.Length != file.Size)
                throw new InvalidDataException("size");
            string hash = Sha256File(path);
            if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("hash");
        }
    }

    static async Task<bool> PatchCoversInstallAsync(UpdateOffer offer, CancellationToken cancel)
    {
        string install = InstallDir();
        var patch = ReadPatchIndex(PatchPath(offer.Version));
        var patchPaths = new HashSet<string>(patch.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        var manifest = await ReadRemoteManifestAsync(offer.Version, cancel).ConfigureAwait(false);
        return PatchCovers(install, manifest, patchPaths);
    }

    static string InstallDir()
    {
        var install = Path.GetDirectoryName(Environment.ProcessPath);
        if (string.IsNullOrEmpty(install))
            install = Path.GetDirectoryName(typeof(AppUpdate).Assembly.Location);
        if (string.IsNullOrEmpty(install))
            throw new InvalidOperationException("path");
        return install;
    }

    static async Task<List<PatchFile>> ReadRemoteManifestAsync(Version version, CancellationToken cancel)
    {
        string url = "https://github.com/Z-oobastik-s/Zwmenu/releases/download/v" + version + "/" + ManifestName;
        if (!IsTrusted(url))
            throw new InvalidDataException("url");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await Http.SendAsync(request, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        return ReadManifestJson(json);
    }

    static List<PatchFile> ReadManifestJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("manifest");
        var list = new List<PatchFile>();
        foreach (var item in files.EnumerateArray())
        {
            string path = item.TryGetProperty("path", out var pathNode) ? pathNode.GetString() ?? "" : "";
            string hash = item.TryGetProperty("sha256", out var hashNode) ? hashNode.GetString() ?? "" : "";
            long size = 0;
            if (item.TryGetProperty("size", out var sizeNode) && sizeNode.TryGetInt64(out var parsed))
                size = parsed;
            path = NormalizeEntry(path);
            if (!IsSafeRelPath(path) || hash.Length != 64 || !IsHex64(hash) || size <= 0)
                throw new InvalidDataException("manifest");
            list.Add(new PatchFile(path, hash.ToLowerInvariant(), size));
        }

        if (list.Count == 0 || list.Count > 8000)
            throw new InvalidDataException("manifest");
        return list;
    }

    static bool PatchCovers(string install, IReadOnlyList<PatchFile> manifest, ISet<string> patchPaths)
    {
        foreach (var file in manifest)
        {
            string path = Path.Combine(install, file.Path.Replace('/', Path.DirectorySeparatorChar));
            bool same = false;
            try
            {
                if (File.Exists(path))
                {
                    var info = new FileInfo(path);
                    same = info.Length == file.Size
                        && string.Equals(Sha256File(path), file.Sha256, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                same = false;
            }

            if (!same && !patchPaths.Contains(file.Path))
                return false;
        }

        return true;
    }

    static void SelfCheckPatchCovers()
    {
        string root = Path.Combine(Path.GetTempPath(), "zwmenu-patch-cover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string keep = Path.Combine(root, "keep.bin");
            string gap = Path.Combine(root, "Fonts");
            Directory.CreateDirectory(gap);
            string font = Path.Combine(gap, "old.ttf");
            File.WriteAllText(keep, "keep");
            File.WriteAllText(font, "old");
            var manifest = new List<PatchFile>
            {
                new("keep.bin", Sha256File(keep), new FileInfo(keep).Length),
                new("Fonts/old.ttf", Sha256File(font), new FileInfo(font).Length)
            };
            var onlyKeep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "keep.bin" };
            if (!PatchCovers(root, manifest, onlyKeep))
                throw new InvalidOperationException("целые файлы отвергнуты");
            File.WriteAllText(font, "new!");
            if (PatchCovers(root, manifest, onlyKeep))
                throw new InvalidOperationException("дырка вне заплатки принята");
            var withFont = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "keep.bin", "Fonts/old.ttf" };
            if (!PatchCovers(root, manifest, withFont))
                throw new InvalidOperationException("файл заплатки отвергнут");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* проверка уже кончилась */ }
        }
    }

    static void WriteApplyScript(string stage, string install)
    {
        var bat = Path.Combine(Path.GetTempPath(), "zwmenu-patch-apply.bat");
        string exe = BatPath(Path.Combine(install, "Zwmenu.exe"));
        string fromDir = BatPath(stage);
        string toDir = BatPath(install);
        string robocopy = Path.Combine(Environment.SystemDirectory, "robocopy.exe");
        var text = new StringBuilder();
        text.AppendLine("@echo off");
        text.AppendLine("set N=0");
        text.AppendLine(":wait");
        text.AppendLine("set /a N=N+1");
        text.AppendLine("ping 127.0.0.1 -n 2 >nul");
        text.AppendLine("tasklist /FI \"IMAGENAME eq Zwmenu.exe\" | find /I \"Zwmenu.exe\" >nul");
        // Пока процесс жив, копировать нельзя. Если так и не закрылся, просто откроем снова.
        text.AppendLine("if not errorlevel 1 (");
        text.AppendLine("  if %N% lss 60 goto wait");
        text.AppendLine("  goto fail");
        text.AppendLine(")");
        text.AppendLine("tasklist /FI \"IMAGENAME eq ZwmenuEditor.exe\" | find /I \"ZwmenuEditor.exe\" >nul");
        text.AppendLine("if not errorlevel 1 (");
        text.AppendLine("  if %N% lss 60 goto wait");
        text.AppendLine("  goto fail");
        text.AppendLine(")");
        text.Append('\"').Append(robocopy).Append("\" \"").Append(fromDir).Append("\" \"").Append(toDir)
            .AppendLine("\" /E /IS /IT /R:8 /W:1 /NFL /NDL /NJH /NJS /nc /ns /np >nul");
        text.AppendLine("if errorlevel 8 goto fail");
        text.Append("if not exist \"").Append(Path.Combine(toDir, "Zwmenu.exe")).AppendLine("\" goto fail");
        text.Append("if not exist \"").Append(Path.Combine(toDir, "Zwmenu.dll")).AppendLine("\" goto fail");
        text.Append("if not exist \"").Append(Path.Combine(toDir, "Fonts", "CascadiaMono-Regular.ttf")).AppendLine("\" goto fail");
        text.Append("if not exist \"").Append(Path.Combine(toDir, "Fonts", "CascadiaMono-Bold.ttf")).AppendLine("\" goto fail");
        text.Append("if not exist \"").Append(Path.Combine(toDir, "Fonts", "NotoSansSymbols2-Regular.ttf")).AppendLine("\" goto fail");
        text.Append("if exist \"").Append(Path.Combine(fromDir, "ZwmenuEditor.exe")).Append("\" if not exist \"")
            .Append(Path.Combine(toDir, "ZwmenuEditor.exe")).AppendLine("\" goto fail");
        text.Append("start \"\" \"").Append(exe).AppendLine("\" --updated");
        text.AppendLine("goto done");
        text.AppendLine(":fail");
        text.Append("start \"\" \"").Append(exe).AppendLine("\" --update-failed");
        text.AppendLine(":done");
        text.Append("rd /s /q \"").Append(fromDir).AppendLine("\"");
        string script = text.ToString();
        foreach (char c in script)
        {
            if (c > 127)
                throw new InvalidOperationException("path");
        }

        File.WriteAllText(bat, script, Encoding.ASCII);
        Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/c \"" + bat + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }

    public static string NormalizeEntry(string path)
    {
        path = (path ?? "").Replace('\\', '/').Trim('/');
        while (path.Contains("//", StringComparison.Ordinal))
            path = path.Replace("//", "/", StringComparison.Ordinal);
        return path;
    }

    public static bool IsSafeRelPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        if (path.StartsWith('/') || path.Contains(':') || path.Contains('\0'))
            return false;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part == "." || part == "..")
                return false;
        }

        return parts.Length > 0;
    }

    public static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    static string BatPath(string path)
    {
        foreach (char c in path)
        {
            if (c > 127)
                return ShortPath(path);
        }

        return path;
    }

    static string ShortPath(string path)
    {
        var buffer = new StringBuilder(520);
        int n = GetShortPathName(path, buffer, buffer.Capacity);
        if (n <= 0 || n >= buffer.Capacity)
            return path;
        return buffer.ToString();
    }

    public static void RememberSkip(Version version)
    {
        var path = SkipPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, version.ToString());
    }

    public static string SetupPath(Version version) =>
        Path.Combine(Path.GetTempPath(), "Zwmenu-Setup-" + version + ".exe");

    public static string PatchPath(Version version) =>
        Path.Combine(Path.GetTempPath(), "Zwmenu-Delta-" + version + ".zip");

    public static bool IsHex64(string text)
    {
        if (text.Length != 64)
            return false;
        foreach (char c in text)
        {
            if (!Uri.IsHexDigit(c))
                return false;
        }

        return true;
    }

    static string AssetPath(UpdateOffer offer) =>
        offer.Kind == UpdateKind.Patch ? PatchPath(offer.Version) : SetupPath(offer.Version);

    public static void SelfCheck()
    {
        if (!TryParseVersion("v1.3.36", out var parsed) || parsed != new Version(1, 3, 36))
            throw new InvalidOperationException("метка версии");
        if (!TryParseVersion("1.10.0-beta", out var beta) || beta != new Version(1, 10, 0))
            throw new InvalidOperationException("хвост метки");
        if (TryParseVersion("не версия", out _))
            throw new InvalidOperationException("мусор принят как версия");

        var older = new Version(1, 3, 35);
        var same = new Version(1, 3, 36);
        var newer = new Version(1, 3, 37);
        if (!ShouldOffer(newer, same, null, manual: false))
            throw new InvalidOperationException("новая версия не предложена");
        if (ShouldOffer(same, same, null, manual: false))
            throw new InvalidOperationException("та же версия предложена");
        if (ShouldOffer(older, same, null, manual: true))
            throw new InvalidOperationException("старая версия предложена");
        if (ShouldOffer(newer, same, newer, manual: false))
            throw new InvalidOperationException("отложенная версия снова предложена");
        if (!ShouldOffer(newer, same, newer, manual: true))
            throw new InvalidOperationException("ручная проверка не показала отложенную версию");

        const string json = """
            {"tag_name":"v9.9.9","assets":[{"name":"Zwmenu-Setup.exe","browser_download_url":"https://github.com/Z-oobastik-s/Zwmenu/releases/download/v9.9.9/Zwmenu-Setup.exe","size":123456789}]}
            """;
        if (!TryParseLatest(json, out var offer) || offer.Version != new Version(9, 9, 9) || offer.Size != 123456789 || offer.Kind != UpdateKind.Setup)
            throw new InvalidOperationException("разбор релиза");
        const string both = """
            {"tag_name":"v9.9.9","assets":[{"name":"Zwmenu-Setup.exe","browser_download_url":"https://github.com/Z-oobastik-s/Zwmenu/releases/download/v9.9.9/Zwmenu-Setup.exe","size":123456789},{"name":"Zwmenu-Delta.zip","browser_download_url":"https://github.com/Z-oobastik-s/Zwmenu/releases/download/v9.9.9/Zwmenu-Delta.zip","size":2500000}]}
            """;
        if (!TryParseLatest(both, out var picked) || picked.Kind != UpdateKind.Patch || picked.Size != 2500000)
            throw new InvalidOperationException("заплатка не выбрана");
        if (picked.SetupUrl == null || picked.SetupSize != 123456789)
            throw new InvalidOperationException("у заплатки нет полного установщика");
        SelfCheckPatchCovers();
        if (!IsTrusted("https://github.com/Z-oobastik-s/Zwmenu/releases/download/v1.3.74/Zwmenu-Delta.zip"))
            throw new InvalidOperationException("адрес заплатки отвергнут");
        if (!IsTrusted("https://github.com/Z-oobastik-s/Zwmenu/releases/download/v1.3.74/Zwmenu.manifest.json"))
            throw new InvalidOperationException("адрес манифеста отвергнут");
        if (IsTrusted("https://github.com/Z-oobastik-s/Zwmenu/releases/download/v1.3.74/Zwmenu-Patch.zip"))
            throw new InvalidOperationException("старое имя заплатки принято");
        if (IsTrusted("https://github.com/Z-oobastik-s/Zwmenu/releases/download/v1.3.74/notes.zip"))
            throw new InvalidOperationException("чужой архив принят");
        if (TryParseLatest("""{"tag_name":"v9.9.9","assets":[{"name":"readme.txt","browser_download_url":"https://example.invalid/readme.txt","size":10}]}""", out _))
            throw new InvalidOperationException("релиз без установщика принят");
        if (TryParseLatest("""{"tag_name":"v9.9.9","assets":[{"name":"Zwmenu-Setup.exe","browser_download_url":"https://evil.example/Zwmenu-Setup.exe","size":123456789}]}""", out _))
            throw new InvalidOperationException("чужой адрес принят");
        if (!IsTrusted("https://github.com/Z-oobastik-s/Zwmenu/releases/download/v1.3.37/Zwmenu-Setup.exe"))
            throw new InvalidOperationException("свой адрес отвергнут");
        if (IsTrusted("http://github.com/Z-oobastik-s/Zwmenu/releases/download/v1.3.37/Zwmenu-Setup.exe"))
            throw new InvalidOperationException("http принят");

        if (!IsSafeRelPath("System.Management.dll"))
            throw new InvalidOperationException("корень отклонён");
        if (!IsSafeRelPath("runtimes/win/lib/net8.0/x.dll"))
            throw new InvalidOperationException("вложенный путь отклонён");
        if (IsSafeRelPath("../x.dll") || IsSafeRelPath("a/../../b.dll") || IsSafeRelPath("C:/x.dll"))
            throw new InvalidOperationException("опасный путь принят");
        if (!IsHex64(new string('a', 64)) || IsHex64("zz" + new string('a', 62)) || IsHex64("abc"))
            throw new InvalidOperationException("проверка sha256");

        SelfCheckPatchRoundTrip();
    }

    static void SelfCheckPatchRoundTrip()
    {
        string root = Path.Combine(Path.GetTempPath(), "zwmenu-patch-self-" + Guid.NewGuid().ToString("N"));
        string stage = Path.Combine(root, "stage");
        string zipPath = Path.Combine(root, "pack.zip");
        Directory.CreateDirectory(stage);
        try
        {
            string nested = Path.Combine(stage, "runtimes", "win");
            Directory.CreateDirectory(nested);
            byte[] payload = Encoding.UTF8.GetBytes("zwmenu-delta-selfcheck");
            string leaf = Path.Combine(nested, "probe.bin");
            File.WriteAllBytes(leaf, payload);
            string exe = Path.Combine(stage, "Zwmenu.exe");
            string dll = Path.Combine(stage, "Zwmenu.dll");
            File.WriteAllBytes(exe, payload);
            File.WriteAllBytes(dll, payload);

            var files = new List<PatchFile>
            {
                new("Zwmenu.exe", Sha256File(exe), new FileInfo(exe).Length),
                new("Zwmenu.dll", Sha256File(dll), new FileInfo(dll).Length),
                new("runtimes/win/probe.bin", Sha256File(leaf), new FileInfo(leaf).Length)
            };
            var index = new
            {
                version = "9.9.9",
                files = files.Select(f => new { path = f.Path, sha256 = f.Sha256, size = f.Size }).ToArray()
            };
            File.WriteAllText(Path.Combine(stage, PatchIndexName), JsonSerializer.Serialize(index), Encoding.UTF8);
            if (File.Exists(zipPath))
                File.Delete(zipPath);
            ZipFile.CreateFromDirectory(stage, zipPath, CompressionLevel.Optimal, false);

            // LooksRight требует минимум 200 КБ для delta. Дополним zip нулями через повторную упаковку большого файла.
            // Для selfcheck вызываем разбор индекса напрямую, без LooksRight.
            var parsed = ReadPatchIndex(zipPath);
            if (parsed.Count != 3)
                throw new InvalidOperationException("индекс заплатки");
            string outDir = Path.Combine(root, "out");
            Directory.CreateDirectory(outDir);
            ExtractPatch(zipPath, outDir, parsed);
            VerifyStage(outDir, parsed);
            if (!File.Exists(Path.Combine(outDir, "runtimes", "win", "probe.bin")))
                throw new InvalidOperationException("вложенный файл заплатки");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* проверка уже кончилась */ }
        }
    }

    static async Task DownloadOnce(UpdateOffer offer, string partial, string finalPath, IProgress<(long Got, long Total)> progress, CancellationToken cancel)
    {
        long have = 0;
        if (File.Exists(partial))
            have = new FileInfo(partial).Length;
        if (offer.Size > 0 && have > offer.Size)
        {
            File.Delete(partial);
            have = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, offer.Url);
        if (have > 0)
            request.Headers.Range = new RangeHeaderValue(have, null);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            TryDelete(partial);
            throw new IOException("range");
        }

        response.EnsureSuccessStatusCode();
        var append = response.StatusCode == HttpStatusCode.PartialContent && have > 0;
        if (!append)
            have = 0;

        var total = offer.Size > 0
            ? offer.Size
            : have + (response.Content.Headers.ContentLength ?? 0);
        await using var input = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        var mode = append ? FileMode.Append : FileMode.Create;
        long got = have;
        long lastReport = 0;
        await using (var output = new FileStream(partial, mode, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
        {
            var buffer = new byte[81920];
            while (true)
            {
                int read;
                using (var stall = new CancellationTokenSource(TimeSpan.FromSeconds(40)))
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, stall.Token))
                    read = await input.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
                if (read == 0)
                    break;
                await output.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                got += read;
                var now = Environment.TickCount64;
                if (total > 0 && (got == total || now - lastReport >= 200))
                {
                    lastReport = now;
                    progress.Report((got, total));
                }
                else if (total <= 0 && now - lastReport >= 200)
                {
                    lastReport = now;
                    progress.Report((got, 0));
                }
            }
        }

        if (total > 0)
            progress.Report((got, total));
        try
        {
            Finish(partial, finalPath, offer);
        }
        catch (InvalidDataException)
        {
            TryDelete(partial);
            throw;
        }
    }

    static void Finish(string partial, string finalPath, UpdateOffer offer)
    {
        using (var check = File.OpenRead(partial))
        {
            if (!LooksRight(check, offer))
                throw new InvalidDataException("file");
        }

        if (File.Exists(finalPath))
            File.Delete(finalPath);
        File.Move(partial, finalPath);
    }

    static bool Ready(string path, UpdateOffer offer)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            using var check = File.OpenRead(path);
            return LooksRight(check, offer);
        }
        catch
        {
            return false;
        }
    }

    static bool LooksRight(Stream check, UpdateOffer offer)
    {
        long min = offer.Kind == UpdateKind.Patch ? 200_000 : 1_000_000;
        if (check.Length < min)
            return false;
        if (offer.Size > 0 && check.Length != offer.Size)
            return false;
        int a = check.ReadByte();
        int b = check.ReadByte();
        if (offer.Kind == UpdateKind.Patch)
            return a == 'P' && b == 'K';
        return a == 'M' && b == 'Z';
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* файл ещё занят */ }
    }

    static async Task<UpdateOffer?> LookAsync()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Http.SendAsync(request, cancel.Token).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancel.Token).ConfigureAwait(false);
        return TryParseLatest(json, out var offer) ? offer : null;
    }

    static Version? Skipped()
    {
        try
        {
            var path = SkipPath();
            if (!File.Exists(path))
                return null;
            return TryParseVersion(File.ReadAllText(path), out var version) ? version : null;
        }
        catch
        {
            return null;
        }
    }

    static string SkipPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu", "update-skip.txt");

    static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0));

    static Version Newer(Version a, Version b) => a >= b ? a : b;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetShortPathName(string path, StringBuilder buffer, int size);

    static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Zwmenu");
        client.Timeout = TimeSpan.FromMinutes(30);
        return client;
    }

    readonly record struct PatchFile(string Path, string Sha256, long Size);
}

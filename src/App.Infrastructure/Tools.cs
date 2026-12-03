using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using App.Core;

namespace App.Infrastructure;

public sealed record ToolResult(int Code, string Output);
public sealed class ProcessRunner
{
    public async Task<ToolResult> Run(string exe, IEnumerable<string> args, CancellationToken ct, int seconds = 120, string? profile = null, IProgress<double>? progress = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var si = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = System.IO.Path.GetDirectoryName(exe)! };
        foreach (var a in args) si.ArgumentList.Add(a);
        if (profile != null) { si.Environment["USERPROFILE"] = profile; si.Environment["HOME"] = profile; }
        si.Environment["PATH"] = System.IO.Path.GetDirectoryName(exe) + System.IO.Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        using var p = new Process { StartInfo = si }; if (!p.Start()) throw new ManagerException("Не удалось запустить компонент.");
        var stdout = new StringBuilder(); var stderr = new StringBuilder();
        async Task Read(StreamReader reader, StringBuilder target)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                if (target.Length + line.Length > 32 * 1024 * 1024) { try { p.Kill(true); } catch { } throw new ManagerException("Ответ компонента превысил допустимый размер."); }
                target.AppendLine(line); var m = Regex.Match(line, @"(?:PROGRESS:|\b)(\d{1,3})(?:%|$)"); if (m.Success && double.TryParse(m.Groups[1].Value, out var n)) progress?.Report(Math.Clamp(n, 0, 100));
            }
        }
        using var registration = timeout.Token.Register(() => { try { p.Kill(true); } catch { } });
        try { var reads = Task.WhenAll(Read(p.StandardOutput, stdout), Read(p.StandardError, stderr)); await p.WaitForExitAsync(timeout.Token); await reads; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ManagerException("Компонент не ответил вовремя. Проверьте подключение и повторите."); }
        return new(p.ExitCode, stdout + "\n" + stderr);
    }
    public async Task<string> Checked(string exe, IEnumerable<string> args, CancellationToken ct, int seconds = 120, string? profile = null, IProgress<double>? progress = null)
    {
        var r = await Run(exe, args, ct, seconds, profile, progress);
        if (r.Code != 0 || Regex.IsMatch(r.Output, @"(?im)^\s*(ERROR:|Error:|.*\bERROR\b.*failed)")) throw new ManagerException(SafeLog.ToolError(r.Output)); return r.Output;
    }
}
public sealed class ToolManager(string root) : IToolManager
{
    public string Root { get; } = root;
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(15) };
    public string Find(string tool)
    {
        var p = Directory.Exists(Root) ? Directory.GetFiles(Root, tool == "ipatool" ? "ipatool*.exe" : tool + ".exe", SearchOption.AllDirectories).FirstOrDefault() : null;
        return p ?? throw new ManagerException($"Компонент {tool} не установлен. Откройте настройки и нажмите «Подготовить компоненты».");
    }
    public string Diagnose()
    {
        var s = new StringBuilder("КОМПОНЕНТЫ\n");
        foreach (var t in new[] { "ipatool", "idevice_id", "ideviceinfo", "ideviceinstaller" }) { try { var p = Find(t); s.AppendLine($"✓ {t} · SHA-256 {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}"); } catch { s.AppendLine($"— {t}: не установлен"); } }
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Apple Mobile Device Service");
        s.AppendLine(key is null ? "— Служба Apple Mobile Device не найдена. Установите Apple Devices с сайта Apple или Microsoft Store." : "✓ Регистрация службы Apple Mobile Device найдена (работа драйвера проверяется при USB-подключении).");
        s.AppendLine("Драйверы Apple автоматически не заменяются. Разблокируйте iPhone и подтвердите доверие."); return s.ToString();
    }
    public async Task Setup(IProgress<double> progress, CancellationToken ct)
    {
        // Pinned official release manifests, never trust a hash calculated only after download.
        var manifest = System.IO.Path.Combine(AppContext.BaseDirectory, "resources", "tools-lock.json");
        if (!File.Exists(manifest)) throw new ManagerException("В комплекте нет проверенного манифеста компонентов.");
        var assets = JsonSerializer.Deserialize<List<ToolAsset>>(await File.ReadAllTextAsync(manifest, ct))!;
        var staging = Root + ".staging-" + Guid.NewGuid().ToString("N"); Directory.CreateDirectory(staging);
        try
        {
            for (int i = 0; i < assets.Count; i++)
            {
                var a = assets[i]; if (!Uri.TryCreate(a.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "github.com") throw new ManagerException("Недоверенный источник компонентов.");
                var zip = System.IO.Path.Combine(staging, $"{i}.zip"); using (var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct)) { response.EnsureSuccessStatusCode(); await using var src = await response.Content.ReadAsStreamAsync(ct); await using var dst = File.Create(zip); await src.CopyToAsync(dst, ct); }
                await using (var stream = File.OpenRead(zip)) { var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)); if (!hash.Equals(a.Sha256, StringComparison.OrdinalIgnoreCase)) throw new ManagerException("Контрольная сумма компонента не совпала. Установка остановлена."); }
                using (var archive = ZipFile.OpenRead(zip))
                {
                    foreach (var e in archive.Entries)
                    {
                        ArchiveSafety.ValidatePath(e.FullName);
                        // Only the Windows tool directory and ipatool release executable are needed.
                        var n = e.FullName.Replace('\\', '/');
                        if (!(n.Contains("windows_amd64/", StringComparison.OrdinalIgnoreCase) || assets.Count == 1 || a.Kind == "ipatool")) continue;
                        if (!n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                        var name = System.IO.Path.GetFileName(n);
                        if (a.Kind != "ipatool" && name.StartsWith("ipatool", StringComparison.OrdinalIgnoreCase)) continue;
                        if (e.Length > 600 * 1024 * 1024L) throw new ManagerException("Недопустимый размер компонента.");
                        e.ExtractToFile(System.IO.Path.Combine(staging, name), true);
                    }
                }
                File.Delete(zip); progress.Report((i + 1) * 100d / assets.Count);
            }
            foreach (var t in new[] { "idevice_id.exe", "ideviceinfo.exe", "ideviceinstaller.exe" }) if (!File.Exists(System.IO.Path.Combine(staging, t))) throw new ManagerException($"Архив не содержит {t}.");
            var runner = new ProcessRunner();
            var installer = await runner.Run(System.IO.Path.Combine(staging, "ideviceinstaller.exe"), ["--help"], ct);
            if (!installer.Output.Contains("install")) throw new ManagerException("Компонент установки не запускается. Проверьте системные зависимости.");
            var ipatool = Directory.GetFiles(staging, "ipatool*.exe").Single();
            var help = await runner.Run(ipatool, [], ct);
            if (!help.Output.Contains("list-purchases")) throw new ManagerException("Неверная версия ipatool.");
            var backup = Root + ".backup";
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            if (Directory.Exists(Root)) Directory.Move(Root, backup);
            try { Directory.Move(staging, Root); } catch { if (Directory.Exists(backup)) Directory.Move(backup, Root); throw; }
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }
    public sealed record ToolAsset(string Kind, string Url, string Sha256);
}
public static class ArchiveSafety
{
    public static void ValidatePath(string name) { var n = name.Replace('\\', '/'); if (n.StartsWith('/') || n.Contains(':') || n.Split('/').Any(s => s == "..")) throw new ManagerException("Архив содержит небезопасный путь."); }
}

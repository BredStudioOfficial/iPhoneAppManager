using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using App.Core;

namespace App.Infrastructure;

public sealed class IconCache(string root, HttpClient? client = null)
{
    const int Limit = 2 * 1024 * 1024;
    readonly HttpClient http = client ?? new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
    public static bool IsAppleArtwork(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase);
    string CachePath(ApplicationRecord app)
    {
        var key = app.BundleId.Length > 0 ? "bundle:" + app.BundleId + ":" + app.Version : app.StoreId.Length > 0 ? "store:" + app.StoreId + ":" + app.Version : app.Icon;
        return Path.Combine(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".img");
    }
    public string Cached(ApplicationRecord app) { var p = CachePath(app); return File.Exists(p) ? p : ""; }
    static bool IsImage(byte[] b) => b.Length >= 24 && b.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) || b.Length >= 4 && b[0] == 255 && b[1] == 216 && b[2] == 255;
    string Save(string path, byte[] bytes)
    {
        if (!IsImage(bytes)) return "";
        // iOS-optimized CgBI PNG is not decoded by WPF; prefer catalog artwork instead.
        if (bytes.Length >= 16 && Encoding.ASCII.GetString(bytes, 12, 4) == "CgBI") return "";
        Directory.CreateDirectory(root); var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, bytes); File.Move(temp, path, true); return path; } finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public async Task<string> Get(ApplicationRecord app, CancellationToken ct)
    {
        var cached = Cached(app); if (cached.Length > 0) return cached;
        if (app.Path.Length > 0 && File.Exists(app.Path))
        {
            var embedded = await Task.Run(() => FromIpa(app), ct); if (embedded.Length > 0) return embedded;
        }
        if (!IsAppleArtwork(app.Icon)) return "";
        var uri = new Uri(app.Icon);
        for (int redirect = 0; redirect < 4; redirect++)
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                if (response.Headers.Location is not { } location) return "";
                uri = new Uri(uri, location); if (!IsAppleArtwork(uri.AbsoluteUri)) return ""; continue;
            }
            response.EnsureSuccessStatusCode(); if (response.Content.Headers.ContentLength > Limit) return "";
            await using var stream = await response.Content.ReadAsStreamAsync(ct); using var data = new MemoryStream(); var buffer = new byte[8192]; int n;
            while ((n = await stream.ReadAsync(buffer, ct)) > 0) { if (data.Length + n > Limit) return ""; data.Write(buffer, 0, n); }
            return Save(CachePath(app), data.ToArray());
        }
        return "";
    }
    string FromIpa(ApplicationRecord app)
    {
        try
        {
            using var zip = ZipFile.OpenRead(app.Path);
            var info = zip.Entries.SingleOrDefault(e => System.Text.RegularExpressions.Regex.IsMatch(e.FullName, @"^Payload/[^/]+\.app/Info\.plist$"));
            if (info == null || info.Length > 4 * 1024 * 1024) return "";
            using var ms = new MemoryStream(); using (var input = info.Open()) input.CopyTo(ms);
            var d = IPADredd.PlistReader.Parse(ms.ToArray()) as Dictionary<string, object>; var names = new List<string>();
            void ReadNames(Dictionary<string, object>? dict) { if (dict?.GetValueOrDefault("CFBundleIconFiles") is System.Collections.IList files) foreach (var x in files) if (x is string name) names.Add(name); }
            ReadNames(d);
            if (d?.GetValueOrDefault("CFBundleIcons") is Dictionary<string, object> icons && icons.GetValueOrDefault("CFBundlePrimaryIcon") is Dictionary<string, object> primary) ReadNames(primary);
            var prefix = info.FullName[..(info.FullName.LastIndexOf('/') + 1)];
            var entries = zip.Entries.Where(e => e.FullName is "iTunesArtwork@2x" or "iTunesArtwork" || e.FullName.StartsWith(prefix, StringComparison.Ordinal) && !e.FullName[prefix.Length..].Contains('/') && names.Any(name => Path.GetFileName(e.FullName).Equals(name, StringComparison.Ordinal) || Path.GetFileName(e.FullName).StartsWith(Path.GetFileNameWithoutExtension(name) + "@", StringComparison.Ordinal) || Path.GetFileName(e.FullName) == name + ".png")).OrderByDescending(e => e.Length);
            foreach (var e in entries) { if (e.Length <= 0 || e.Length > Limit) continue; using var bytes = new MemoryStream(); using (var input = e.Open()) input.CopyTo(bytes); var result = Save(CachePath(app), bytes.ToArray()); if (result.Length > 0) return result; }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException or ArgumentException or InvalidOperationException or OverflowException or IndexOutOfRangeException or System.Xml.XmlException) { }
        return "";
    }
}

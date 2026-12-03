using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using App.Core;

namespace App.Infrastructure;

public sealed class StoreService(IToolManager tools, ProcessRunner runner, ISecretStore secrets, string root, HttpClient? catalogClient = null, IconCache? artworkCache = null) : IStoreService, IDownloadService
{
    public event Action<string>? LoginStatus;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly HttpClient http = catalogClient ?? new() { Timeout = TimeSpan.FromSeconds(45) };
    readonly IconCache artwork = artworkCache ?? new(Path.Combine(root, "icons"));
    string Profile(Account a) => System.IO.Path.Combine(root, "accounts", a.Id);
    async Task<T> Session<T>(Account account, Func<string, Task<T>> action, CancellationToken ct)
    {
        await gate.WaitAsync(ct); var home = Profile(account);
        try { Directory.CreateDirectory(home); secrets.Unseal(home); return await action(home); }
        finally { try { secrets.Seal(home); } finally { gate.Release(); } }
    }
    public async Task<Account> Login(Account account, Func<string, Task<string?>> prompt, CancellationToken ct)
    {
        return await Session(account, async home =>
        {
            var r = await ConsoleLogin.Run(tools.Find("ipatool"), ["auth", "login", "-e", account.Label, "--format", "json"], home, prompt, ct, new Progress<string>(message => LoginStatus?.Invoke(message)));
            if (r.Code != 0) throw new ManagerException(r.Output);
            if (!File.Exists(Path.Combine(home, ".ipatool", "account"))) throw new ManagerException("Сессия Apple ID не сохранена. Повторите вход.");
            var j = ParseJson(r.Output);
            if (!j.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True) throw new ManagerException("Apple ID не подтвердил авторизацию.");
            return ResolveAccountRegion(account, j);
        }, ct);
    }
    public static Account ResolveAccountRegion(Account account, JsonElement info)
    {
        if (info.ValueKind == JsonValueKind.Object && info.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True &&
            info.TryGetProperty("storefront", out var storefront) && storefront.ValueKind == JsonValueKind.String &&
            Regex.IsMatch(storefront.GetString() ?? "", @"\A[a-zA-Z]{2}\z"))
            return account with { Region = storefront.GetString()!.ToLowerInvariant() };
        return account;
    }
    public Task Forget(Account account) => Session(account, home => { Directory.Delete(home, true); return Task.FromResult(true); }, CancellationToken.None);
    public async Task<IReadOnlyList<ApplicationRecord>> Purchases(Account account, CancellationToken ct)
    {
        return await Session(account, async home =>
        {
            var output = await runner.Checked(tools.Find("ipatool"), ["list-purchases", "--all", "--format", "json"], ct, 600, home);
            var unique = ParsePurchaseHistory(output, account);
            try { await SearchMetadata(unique, account.Region, ct); }
            catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException || e is OperationCanceledException && !ct.IsCancellationRequested) { }
            return (IReadOnlyList<ApplicationRecord>)unique;
        }, ct);
    }
    public static List<ApplicationRecord> ParsePurchaseHistory(string output, Account account)
    {
        var json = ParseJson(output);
        if (json.TryGetProperty("success", out var success) && success.ValueKind != JsonValueKind.True || !json.TryGetProperty("apps", out var apps) || apps.ValueKind != JsonValueKind.Array)
            throw new ManagerException("Apple не вернула распознаваемую историю покупок. Сохранённая библиотека не изменена.");
        var result = new List<ApplicationRecord>();
        foreach (var item in apps.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String)
                throw new ManagerException("Ответ не похож на историю покупок. Результаты каталога не добавлены в библиотеку.");
            if (kind.GetString() is not ("iOS App" or "iPhone App" or "iPad App")) continue;
            string V(string key) => item.TryGetProperty(key, out var value) ? value.ToString() : "";
            var id = V("id"); if (!Regex.IsMatch(id, @"\A[0-9]+\z")) continue;
            var name = V("name");
            result.Add(new() { StoreId = id, Name = name.Length > 0 ? name : "Приложение без названия", AccountId = account.Id, AccountLabel = account.Label, Status = "Право повторной загрузки не проверено" });
        }
        return result.DistinctBy(x => x.StoreId).ToList();
    }
    public async Task SearchMetadata(IList<ApplicationRecord> apps, string region, CancellationToken ct)
    {
        if (!Regex.IsMatch(region, @"^[a-zA-Z]{2}$")) return; // Preserve purchase history even when Apple did not expose a country.
        foreach (var batch in apps.Where(x => Regex.IsMatch(x.StoreId, @"^\d+$")).Chunk(100))
        {
            using var response = await http.GetAsync("https://itunes.apple.com/lookup?entity=software&country=" + region + "&id=" + string.Join(',', batch.Select(x => x.StoreId)), ct); response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            foreach (var item in json.RootElement.GetProperty("results").EnumerateArray())
            {
                string V(string key) => item.TryGetProperty(key, out var v) ? v.ToString() : "";
                var found = batch.FirstOrDefault(x => x.StoreId == V("trackId")); if (found == null) continue;
                found.BundleId = V("bundleId"); found.Version = V("version"); found.MinimumIOS = V("minimumOsVersion"); found.Artist = V("artistName");
                if (found.Name.Length == 0 && V("trackName").Length > 0) found.Name = V("trackName"); long.TryParse(V("fileSizeBytes"), out var size); found.Size = size;
                var icon = V("artworkUrl60"); if (Uri.TryCreate(icon, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase)) found.Icon = icon;
            }
        }
        await FillIcons(apps, region, ct, false);
    }
    public async Task<int> FillIcons(IList<ApplicationRecord> apps, string region, CancellationToken ct, bool lookupMissing = true)
    {
        if (!Regex.IsMatch(region, @"^[a-zA-Z]{2}$")) return 0;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct); budget.CancelAfter(TimeSpan.FromSeconds(20));
        using var parallel = new SemaphoreSlim(4);
        async Task<(ApplicationRecord App, string Icon)> Fetch(ApplicationRecord app)
        {
            bool entered = false;
            try
            {
                await parallel.WaitAsync(budget.Token); entered = true;
                var existing = await artwork.Get(app, budget.Token); if (existing.Length > 0) return (app, existing);
                if (!lookupMissing || app.BundleId.Length == 0) return (app, "");
                using var response = await http.GetAsync("https://itunes.apple.com/lookup?bundleId=" + Uri.EscapeDataString(app.BundleId) + "&country=" + region, budget.Token); response.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(budget.Token));
                foreach (var item in doc.RootElement.GetProperty("results").EnumerateArray())
                {
                    if (!item.TryGetProperty("bundleId", out var bundle) || bundle.GetString() != app.BundleId) continue;
                    var url = item.TryGetProperty("artworkUrl100", out var image) ? image.GetString() : null;
                    if (!IconCache.IsAppleArtwork(url ?? "")) continue;
                    // Catalog version/name must never overwrite the version actually read from the phone.
                    var iconApp = new ApplicationRecord { BundleId = app.BundleId, Version = app.Version, Icon = url! };
                    return (app, await artwork.Get(iconApp, budget.Token));
                }
            }
            catch (Exception e) when (e is HttpRequestException or IOException or System.Text.Json.JsonException or OperationCanceledException or InvalidOperationException) { }
            finally { if (entered) parallel.Release(); }
            return (app, "");
        }
        var result = await Task.WhenAll(apps.Select(Fetch)); ct.ThrowIfCancellationRequested();
        foreach (var item in result) if (item.Icon.Length > 0) item.App.Icon = item.Icon;
        return result.Count(x => x.Icon.Length > 0);
    }
    public async Task<IReadOnlyList<ApplicationRecord>> Search(string term, string region, CancellationToken ct)
    {
        if (!Regex.IsMatch(region, @"^[a-zA-Z]{2}$")) throw new ManagerException("Регион магазина не определён. Укажите его в настройках Apple ID → «Указать регион вручную».");
        using var response = await http.GetAsync("https://itunes.apple.com/search?entity=software&limit=50&country=" + region + "&term=" + Uri.EscapeDataString(term), ct); response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)); var apps = new List<ApplicationRecord>();
        foreach (var j in doc.RootElement.GetProperty("results").EnumerateArray())
        {
            string V(string key) => j.TryGetProperty(key, out var v) ? v.ToString() : "";
            long.TryParse(V("fileSizeBytes"), out var size);
            var icon = V("artworkUrl60");
            if (!Uri.TryCreate(icon, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.Host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase)) icon = "";
            apps.Add(new() { StoreId = V("trackId"), BundleId = V("bundleId"), Name = V("trackName"), Version = V("version"), Artist = V("artistName"), MinimumIOS = V("minimumOsVersion"), Icon = icon, Size = size, Status = "Каталог · право загрузки не проверено" });
        }
        await FillIcons(apps, region, ct, false);
        return apps;
    }
    public async Task<ApplicationRecord> Download(Account account, ApplicationRecord app, string folder, IProgress<double> progress, CancellationToken ct)
    {
        if (!Regex.IsMatch(app.StoreId, @"^\d+$")) throw new ManagerException("Для загрузки нужен числовой App Store ID.");
        Directory.CreateDirectory(folder);
        var space = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(folder))!);
        if (space.AvailableFreeSpace < Math.Max(app.Size * 2, 256L * 1024 * 1024)) throw new ManagerException("Недостаточно места для загрузки IPA.");
        return await Session(account, async home =>
        {
            var temp = System.IO.Path.Combine(folder, ".download-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
            try
            {
                await runner.Checked(tools.Find("ipatool"), ["download", "-i", app.StoreId, "-o", System.IO.Path.Combine(temp, "app.ipa"), "--format", "json"], ct, 3600, home, progress);
                var files = Directory.GetFiles(temp, "*.ipa", SearchOption.AllDirectories); if (files.Length != 1) throw new ManagerException("Компонент не создал единственный файл IPA. Загрузка не подтверждена.");
                var inspected = IpaPackages.Inspect(files[0]);
                if (app.BundleId.Length > 0 && app.BundleId != inspected.BundleId) throw new ManagerException("Bundle ID загруженного IPA не совпадает с выбранным приложением. Установка заблокирована.");
                var local = IpaPackages.Import(files[0], folder); local.AccountId = account.Id; local.AccountLabel = account.Label; local.StoreId = app.StoreId; local.Icon = app.Icon; local.Status = "Загружено"; return local;
            }
            finally { Directory.Delete(temp, true); }
        }, ct);
    }
    public static JsonElement ParseJson(string text)
    {
        foreach (var line in text.Split('\n').Reverse()) { try { using var doc = JsonDocument.Parse(line); if (doc.RootElement.ValueKind == JsonValueKind.Object) return doc.RootElement.Clone(); } catch (JsonException) { } }
        throw new ManagerException("Не удалось разобрать JSON-ответ ipatool.");
    }
}

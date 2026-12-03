using System.Text;
using System.Text.RegularExpressions;
using App.Core;

namespace App.Infrastructure;

public sealed class DeviceService(IToolManager tools, ProcessRunner runner) : IDeviceService, IInstallService
{
    readonly SemaphoreSlim installation = new(1, 1);
    public async Task<string[]> ConnectedIds(CancellationToken ct)
    {
        var output = await runner.Checked(tools.Find("idevice_id"), ["-l"], ct, 15);
        return output.Split('\n').Select(x => x.Trim()).Where(x => Regex.IsMatch(x, @"^(?:[a-fA-F0-9]{40}|[a-fA-F0-9]{8}-[a-fA-F0-9]{16})$")).Distinct().Order().ToArray();
    }
    public async Task<IReadOnlyList<Device>> Scan(CancellationToken ct)
    {
        var ids = await ConnectedIds(ct);
        var result = new List<Device>();
        foreach (var id in ids)
        {
            var info = ParseInfo(await runner.Checked(tools.Find("ideviceinfo"), ["-u", id], ct, 30));
            if (!info.ContainsKey("ProductVersion")) throw new ManagerException("Не удалось прочитать данные iPhone. Разблокируйте устройство и подтвердите доверие.");
            var disk = ParseInfo(await runner.Checked(tools.Find("ideviceinfo"), ["-u", id, "-q", "com.apple.disk_usage"], ct, 30));
            var storage = ParseStorage(disk);
            string appleId = "";
            try
            {
                var account = await runner.Run(tools.Find("ideviceinfo"), ["-u", id, "-q", "com.apple.itunesstored", "-k", "AppleID", "-x"], ct, 10);
                if (account.Code == 0) appleId = DeviceAccounts.ParseAppleId(account.Output);
            }
            catch (ManagerException) { /* Optional lockdown key is not available on every iOS version. */ }
            result.Add(new(id, info.GetValueOrDefault("DeviceName", "iPhone"), info.GetValueOrDefault("ProductType", "Неизвестная модель"), info["ProductVersion"], storage.Total, storage.Free, appleId));
        }
        return result;
    }
    public static Dictionary<string, string> ParseInfo(string s) => s.Split('\n').Where(x => x.Contains(':')).Select(x => x.Split(':', 2)).GroupBy(x => x[0].Trim()).ToDictionary(x => x.Key, x => x.Last()[1].Trim());
    public static (long Total, long Free) ParseStorage(IReadOnlyDictionary<string, string> values)
    {
        long Read(string key) => values.TryGetValue(key, out var text) && long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number) && number >= 0 ? number : -1;
        var total = Read("TotalDiskCapacity"); var free = Read("AmountDataAvailable");
        // TotalDataAvailable is not a reliable free-space value on current iOS/APFS.
        if (total > 0 && free > total) free = -1;
        return (Math.Max(0, total), free);
    }
    public async Task<IReadOnlyList<ApplicationRecord>> Apps(Device d, CancellationToken ct)
    {
        var output = await runner.Checked(tools.Find("ideviceinstaller"), ["-u", d.Id, "list", "--user", "--xml"], ct, 180);
        return ParseApps(output);
    }
    public static IReadOnlyList<ApplicationRecord> ParseApps(string output)
    {
        var start = output.IndexOf("<?xml", StringComparison.Ordinal); if (start < 0) start = output.IndexOf("<plist", StringComparison.Ordinal); var end = output.LastIndexOf("</plist>", StringComparison.Ordinal);
        if (start < 0 || end < 0) throw new ManagerException("Формат списка приложений не распознан. Обновите компонент ideviceinstaller.");
        var data = IPADredd.PlistReader.Parse(Encoding.UTF8.GetBytes(output[start..(end + 8)]));
        if (data is not System.Collections.IList list) throw new ManagerException("Ответ устройства не является списком приложений.");
        var result = new List<ApplicationRecord>();
        foreach (var item in list)
        {
            if (item is not Dictionary<string, object> dict) throw new ManagerException("Некорректная запись приложения устройства.");
            string V(string key) => dict.GetValueOrDefault(key)?.ToString() ?? "";
            if (V("CFBundleIdentifier").Length == 0) continue;
            result.Add(new() { BundleId = V("CFBundleIdentifier"), Name = V("CFBundleDisplayName").Length > 0 ? V("CFBundleDisplayName") : V("CFBundleName"), Version = V("CFBundleShortVersionString"), MinimumIOS = V("MinimumOSVersion"), Status = "Установлено" });
        }
        return result;
    }
    public async Task Install(Device device, ApplicationRecord app, IProgress<double> progress)
    {
        await installation.WaitAsync();
        try
        {
            var metadata = IpaPackages.Inspect(app.Path);
            if (Versions.Compare(metadata.MinimumIOS, device.IOS) is > 0) throw new ManagerException($"Приложению нужна iOS {metadata.MinimumIOS}. На устройстве iOS {device.IOS}.");
            if (device.Free >= 0 && device.Free < metadata.Size + metadata.ExpandedSize) throw new ManagerException("Недостаточно места на iPhone с учётом распаковки приложения.");
            var before = await Apps(device, CancellationToken.None);
            var prior = before.FirstOrDefault(x => x.BundleId == metadata.BundleId);
            if(prior!=null && Versions.Compare(metadata.Version,prior.Version) is <0) throw new ManagerException("На iPhone уже установлена более новая версия. Понижение отменено.");
            var command = prior!=null ? "upgrade" : "install";
            await runner.Checked(tools.Find("ideviceinstaller"), ["-u", device.Id, command, app.Path], CancellationToken.None, 1800, progress: progress);
            var installed = await Apps(device, CancellationToken.None);
            var found = installed.FirstOrDefault(x => x.BundleId == metadata.BundleId);
            if (found is null || found.Version != metadata.Version) throw new ManagerException("Установка не подтверждена: приложение нужной версии не найдено при повторном сканировании. Проверьте устройство.");
            progress.Report(100);
        }
        finally { installation.Release(); }
    }
}

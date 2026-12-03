using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Numerics;

namespace App.Core;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null) { if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; Changed(name); return true; }
    public void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
public record Device(string Id, string Name, string Model, string IOS, long Total, long Free, string StoreAppleId = "")
{
    public string ModelName => Model switch
    {
        "iPhone13,1" => "iPhone 12 mini",
        "iPhone13,2" => "iPhone 12",
        "iPhone13,3" => "iPhone 12 Pro",
        "iPhone13,4" => "iPhone 12 Pro Max",
        "iPhone14,2" => "iPhone 13 Pro",
        "iPhone14,3" => "iPhone 13 Pro Max",
        "iPhone14,4" => "iPhone 13 mini",
        "iPhone14,5" => "iPhone 13",
        "iPhone14,6" => "iPhone SE (3-го поколения)",
        "iPhone14,7" => "iPhone 14",
        "iPhone14,8" => "iPhone 14 Plus",
        "iPhone15,2" => "iPhone 14 Pro",
        "iPhone15,3" => "iPhone 14 Pro Max",
        "iPhone15,4" => "iPhone 15",
        "iPhone15,5" => "iPhone 15 Plus",
        "iPhone16,1" => "iPhone 15 Pro",
        "iPhone16,2" => "iPhone 15 Pro Max",
        _ => Model
    };
    public string StorageText => Total > 0 ? (Free >= 0 ? $"{Free / 1_000_000_000d:N2} ГБ свободно по USB из {Total / 1_000_000_000d:N0} ГБ" : "Свободное место по USB недоступно · всего " + $"{Total / 1_000_000_000d:N0} ГБ") : "Объём памяти по USB недоступен";
    public override string ToString() => Name + " · " + ModelName;
}
public static class DeviceAccounts
{
    public static string ParseAppleId(string xml)
    {
        try
        {
            using var reader = System.Xml.XmlReader.Create(new System.IO.StringReader(xml), new() { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 8192 });
            var doc = System.Xml.Linq.XDocument.Load(reader);
            var value = doc.Root?.Name.LocalName == "plist" ? doc.Root.Elements().SingleOrDefault() : null;
            var id = value?.Name.LocalName == "string" ? value.Value.Trim() : "";
            return System.Text.RegularExpressions.Regex.IsMatch(id, @"^[^\s@<>/*\\]+@[^\s@<>/*\\]+\.[^\s@<>/*\\]+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant) ? id : "";
        }
        catch (Exception e) when (e is System.Xml.XmlException or InvalidOperationException) { return ""; }
    }
    public static Account? Select(Device device, IEnumerable<Account> accounts, string? linkedId)
    {
        var saved = accounts.ToList();
        // An explicit choice also supports using account B while iCloud/account A is on the phone.
        return saved.FirstOrDefault(a => a.Id == linkedId) ?? saved.FirstOrDefault(a => device.StoreAppleId.Length > 0 && a.Label.Equals(device.StoreAppleId, StringComparison.OrdinalIgnoreCase));
    }
}
public record Account(string Id, string Label, string Region = "ru") { public override string ToString() => Label; }
public class ApplicationRecord : Observable
{
    public string StoreId { get; set; } = "";
    public string BundleId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string MinimumIOS { get; set; } = "";
    public string InstalledVersion { get; set; } = "";
    public string Artist { get; set; } = "";
    string icon = "";
    public string Icon { get => icon; set => Set(ref icon, value); }
    public string Status { get; set; } = "Не проверено";
    public long Size { get; set; }
    public long ExpandedSize { get; set; }
    public string Path { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string AccountLabel { get; set; } = "Не указан";
    public string SizeText => Size > 0 ? $"{Size / 1048576d:N1} МБ" : "—";
}
public class Job : Observable
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Kind { get; set; } = "Загрузка";
    public ApplicationRecord App { get; set; } = new();
    public string DeviceId { get; set; } = "";
    public string AccountId { get; set; } = "";
    string status = "В очереди", detail = ""; double progress;
    public string Status { get => status; set => Set(ref status, value); }
    public string Detail { get => detail; set => Set(ref detail, value); }
    public double Progress { get => progress; set => Set(ref progress, value); }
    public bool CancelRequested { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;
    public string Name => App.Name;
}
public sealed class ManagerException(string message) : Exception(message);
public static class QueueRecovery
{
    public static void Restore(IEnumerable<Job> jobs) { foreach (var job in jobs) if (job.Status is "Выполняется" or "В очереди") { job.Status = "Прервано"; job.Detail = "Программа была закрыта. Повторите задание для безопасного запуска заново."; } }
}
public interface IDeviceService { Task<IReadOnlyList<Device>> Scan(CancellationToken ct); Task<IReadOnlyList<ApplicationRecord>> Apps(Device device, CancellationToken ct); }
public interface IStoreService { Task Forget(Account account); Task<Account> Login(Account account, Func<string, Task<string?>> prompt, CancellationToken ct); Task<IReadOnlyList<ApplicationRecord>> Purchases(Account account, CancellationToken ct); Task SearchMetadata(IList<ApplicationRecord> apps, string region, CancellationToken ct); }
public interface IDownloadService { Task<ApplicationRecord> Download(Account account, ApplicationRecord app, string folder, IProgress<double> progress, CancellationToken ct); }
public interface IInstallService { Task Install(Device device, ApplicationRecord app, IProgress<double> progress); }
public interface ISecretStore { void Seal(string directory); void Unseal(string directory); }
public interface IToolManager { string Find(string tool); Task Setup(IProgress<double> progress, CancellationToken ct); string Diagnose(); }
public static class Versions
{
    public static int? Compare(string a, string b)
    {
        var x = a.Split('.'); var y = b.Split('.');
        if (x.Concat(y).Any(s => s.Length == 0 || !s.All(char.IsAsciiDigit))) return null;
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++) { var v = BigInteger.Parse(i < x.Length ? x[i] : "0").CompareTo(BigInteger.Parse(i < y.Length ? y[i] : "0")); if (v != 0) return v; }
        return 0;
    }
    public static void Match(IList<ApplicationRecord> purchases, IReadOnlyList<ApplicationRecord>? installed)
    {
        foreach (var app in purchases)
        {
            app.InstalledVersion = "";
            if (installed is null) { app.Status = "Устройство не просканировано"; continue; }
            if (string.IsNullOrEmpty(app.BundleId) && string.IsNullOrEmpty(app.StoreId)) { app.Status = "Не сопоставлено"; continue; }
            var found = installed.FirstOrDefault(x => (!string.IsNullOrEmpty(app.BundleId) && x.BundleId == app.BundleId) || (!string.IsNullOrEmpty(app.StoreId) && x.StoreId == app.StoreId));
            if (found is null) { app.Status = string.IsNullOrEmpty(app.BundleId) ? "Не сопоставлено" : "Отсутствует на iPhone"; continue; }
            app.InstalledVersion = found.Version;
            app.Status = Compare(app.Version, found.Version) is > 0 ? "Доступно обновление" : "Установлено";
        }
    }
}

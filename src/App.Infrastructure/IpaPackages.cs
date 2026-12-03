using System.IO.Compression;
using System.Text.RegularExpressions;
using App.Core;

namespace App.Infrastructure;

public static class IpaPackages
{
    public static ApplicationRecord Inspect(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Count > 250000) throw new ManagerException("Слишком много файлов в IPA.");
            long total = 0;
            foreach (var e in zip.Entries) { ArchiveSafety.ValidatePath(e.FullName); total = checked(total + e.Length); if (total > 32L * 1024 * 1024 * 1024) throw new ManagerException("Распакованный IPA превышает 32 ГБ."); }
            var infos = zip.Entries.Where(e => Regex.IsMatch(e.FullName, @"^Payload/[^/]+\.app/Info\.plist$")).ToArray();
            if (infos.Length != 1) throw new ManagerException("IPA должен содержать ровно одно основное приложение Payload/*.app.");
            var entry = infos[0]; if (entry.Length > 4 * 1024 * 1024) throw new ManagerException("Слишком большой Info.plist.");
            using var ms = new MemoryStream(); using (var stream = entry.Open()) stream.CopyTo(ms);
            if (IPADredd.PlistReader.Parse(ms.ToArray()) is not Dictionary<string, object> d) throw new ManagerException("Некорректный Info.plist.");
            string Get(string key) => d.TryGetValue(key, out var v) ? v?.ToString() ?? "" : "";
            var bundle = Get("CFBundleIdentifier"); var version = Get("CFBundleShortVersionString"); if (string.IsNullOrWhiteSpace(bundle) || string.IsNullOrWhiteSpace(version)) throw new ManagerException("В IPA нет идентификатора или версии приложения.");
            var name = Get("CFBundleDisplayName"); if (name.Length == 0) name = Get("CFBundleName");
            return new() { BundleId = bundle, Name = name.Length > 0 ? name : bundle, Version = version, MinimumIOS = Get("MinimumOSVersion"), Path = System.IO.Path.GetFullPath(path), Size = new FileInfo(path).Length, ExpandedSize = total, Status = "Локальный IPA" };
        }
        catch (ManagerException) { throw; }
        catch (Exception e) when (e is InvalidDataException or FormatException or ArgumentException or IndexOutOfRangeException or OverflowException) { throw new ManagerException("Повреждённый или неподдерживаемый IPA / Info.plist."); }
    }
    public static ApplicationRecord? FindLocalCopy(ApplicationRecord selected, IEnumerable<ApplicationRecord> copies)
    {
        return copies.FirstOrDefault(copy => File.Exists(copy.Path) &&
            (selected.AccountId.Length == 0 || copy.AccountId == selected.AccountId) &&
            (selected.Version.Length == 0 || copy.Version == selected.Version) &&
            (selected.BundleId.Length > 0 ? copy.BundleId == selected.BundleId : selected.StoreId.Length > 0 && copy.StoreId == selected.StoreId));
    }
    public static ApplicationRecord Preserve(ApplicationRecord source, string folder)
    {
        if (!File.Exists(source.Path)) throw new ManagerException("Файл IPA не найден. Импортируйте его или скачайте приложение через Apple ID.");
        var actual = Inspect(source.Path);
        if (source.BundleId.Length > 0 && actual.BundleId != source.BundleId) throw new ManagerException("Файл IPA относится к другому приложению. Сохранение отменено.");
        if (source.Version.Length > 0 && actual.Version != source.Version) throw new ManagerException("На ПК найден IPA другой версии. Сохранение отменено.");
        var saved = Import(source.Path, folder);
        saved.AccountId = source.AccountId; saved.AccountLabel = source.AccountLabel; saved.StoreId = source.StoreId; saved.Icon = source.Icon;
        saved.Status = "Сохранено в программе"; return saved;
    }
    public static ApplicationRecord Import(string source, string folder)
    {
        var app = Inspect(source); Directory.CreateDirectory(folder);
        // Content identity avoids collisions and unsafe metadata in filenames.
        using var stream = File.OpenRead(source); var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
        var destination = System.IO.Path.Combine(folder, hash + ".ipa");
        if (!System.IO.Path.GetFullPath(source).Equals(destination, StringComparison.OrdinalIgnoreCase) && !File.Exists(destination))
        {
            var temp = destination + ".partial";
            try { File.Copy(source, temp, true); Inspect(temp); File.Move(temp, destination, true); } finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        app.Path = destination; return app;
    }
}

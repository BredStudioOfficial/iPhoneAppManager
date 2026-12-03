namespace App.Core;

public enum StoreAvailability { Unknown, Checking, Available, RegionUnavailable, NotFound, Failed }
public sealed record AppMetadata(string StoreId, string BundleId, string Name, string Version, string MinimumIOS, string Artist, string Artwork, long Size, string ReleaseDate, string Notes, string Region, StoreAvailability Availability, DateTimeOffset CheckedAt);
public static class ProductLinks { public const string DonationUrl = "https://pay.cloudtips.ru/p/332f8072"; }
public sealed class AppRow : Observable
{
    public required ApplicationRecord Source { get; init; }
    public ApplicationRecord? Installed { get; init; }
    public ApplicationRecord? Local { get; init; }
    public AppMetadata? Metadata { get; init; }
    public Device? Device { get; init; }
    public bool DeviceScanned { get; init; }
    public bool HasAccount { get; init; }
    public bool Checking { get; init; }
    public Job? Operation { get; init; }
    public void RefreshOperation(){foreach(var name in new[]{nameof(Progress),nameof(Working),nameof(CanAct),nameof(ActionEnabled),nameof(ActionText)})Changed(name);}
    public string Name => Source.Name.Length > 0 ? Source.Name : Metadata?.Name ?? "Без названия";
    public string Icon => Source.Icon.Length > 0 ? Source.Icon : Local?.Icon ?? "";
    public string BundleId => Source.BundleId.Length > 0 ? Source.BundleId : Metadata?.BundleId ?? "";
    public string StoreId => Metadata?.StoreId is { Length: > 0 } id ? id : Source.StoreId;
    public string Artist => Metadata?.Artist ?? Source.Artist;
    public string AccountLabel => UseLocal ? Local!.AccountLabel : Source.AccountLabel;
    public string InstalledVersion => Installed?.Version ?? (DeviceScanned ? "—" : "Неизвестно");
    public string AvailableVersion => Metadata?.Version is { Length: > 0 } v ? v : Source.Path.Length == 0 && !ReferenceEquals(Source, Installed) ? Source.Version : "";
    public string AvailableVersionText => TargetVersion.Length>0?TargetVersion+(UseLocal?" · IPA":""):"Неизвестно";
    public bool UseLocal => Local != null && (AvailableVersion.Length == 0 || Versions.Compare(Local.Version, AvailableVersion) is >= 0);
    public string TargetVersion => UseLocal ? Local!.Version : AvailableVersion;
    public string TargetMinimumIOS => UseLocal ? Local!.MinimumIOS : Metadata?.MinimumIOS ?? Source.MinimumIOS;
    public string MinimumText => TargetMinimumIOS.Length > 0 ? TargetMinimumIOS : "Неизвестно";
    public string InstalledMinimumText => Installed?.MinimumIOS is { Length: > 0 } v ? v : "Неизвестно";
    public bool Incompatible => Device != null && Versions.Compare(TargetMinimumIOS, Device.IOS) is > 0;
    public string Compatibility => Device == null || TargetMinimumIOS.Length == 0 || Versions.Compare(TargetMinimumIOS,Device.IOS)==null ? "Неизвестно" : Incompatible ? "Несовместимо" : "Совместимо";
    public string Installation => !DeviceScanned ? "Неизвестно" : Installed != null ? "Установлено" : "Не установлено";
    public int? Comparison => Installed == null ? null : Versions.Compare(TargetVersion,Installed.Version);
    public bool HasUpdate => Installed != null && Comparison is > 0;
    public bool HasLocal => Local != null;
    public bool CanObtain => UseLocal || HasAccount && StoreId.Length > 0 && Metadata?.Availability != StoreAvailability.RegionUnavailable;
    public string Availability => Checking ? "Проверяется" : (Metadata?.Availability ?? StoreAvailability.Unknown) switch { StoreAvailability.Available=>"Доступно",StoreAvailability.RegionUnavailable=>"Недоступно в регионе",StoreAvailability.NotFound=>"Не найдено",StoreAvailability.Failed=>"Не удалось проверить",_=>"Неизвестно" };
    public string UpdateState => Checking ? "Проверяется" : !DeviceScanned ? "Неизвестно" : Installed == null ? "Не установлено" : HasUpdate ? Incompatible ? "Обновление несовместимо" : !CanObtain ? "Новая версия, нет источника" : "Доступно обновление" : Metadata?.Availability==StoreAvailability.Failed ? "Не удалось проверить" : Comparison is 0 ? "Актуальная версия" : Comparison is < 0 ? "Установлена более новая" : "Неизвестно";
    public bool Working => Operation?.Status=="Выполняется" || Operation?.Status=="В очереди";
    public double Progress => Operation?.Progress ?? 0;
    public bool CanAct => Device!=null && DeviceScanned && !Incompatible && CanObtain && !Working && !(Installed!=null && (TargetVersion.Length==0 || Comparison==null || Comparison is < 0));
    public bool CanBulkUpdate => HasUpdate && CanAct && (UseLocal || Metadata?.Availability==StoreAvailability.Available);
    public bool ActionEnabled => CanAct || Device!=null && DeviceScanned && !UseLocal && !HasAccount && StoreId.Length>0 && !Working;
    public string ActionText => Working ? Operation?.Status=="В очереди" ? "В очереди" : Operation!.Detail.StartsWith("Установка") ? "Установка…" : "Загрузка…" : Device==null || !DeviceScanned ? "Подключите iPhone" : Incompatible ? "Несовместимо" : Installed!=null && Comparison is <0 ? "Версия новее" : Installed!=null && (TargetVersion.Length==0 || Comparison==null) ? "Версия неизвестна" : !UseLocal && !HasAccount ? "Войти в Apple ID" : !CanObtain ? "Недоступно" : Operation?.Status=="Ошибка" ? "Повторить" : HasUpdate ? "Обновить" : Installed!=null ? "Переустановить" : "Установить";
    public string ReleaseDate => Metadata?.ReleaseDate ?? "";
    public string ReleaseNotes => Metadata?.Notes ?? "Примечания к выпуску недоступны.";
    public long Size => UseLocal ? Local!.Size : Metadata?.Size ?? Source.Size;
    public string SizeText => Size>0 ? $"{Size/1048576d:N1} МБ" : "Неизвестно";
}
public sealed record AppFilters(string Installation="Все",string Availability="Все",string Compatibility="Все",string Updates="Все",string Local="Все",string Account="Все",string Query="")
{
    public bool Matches(AppRow row) => (Installation=="Все"||row.Installation==Installation) && (Availability=="Все"||row.Availability==Availability||(Availability=="Неизвестно"&&row.Availability is "Неизвестно" or "Не удалось проверить")) && (Compatibility=="Все"||row.Compatibility==Compatibility) && (Updates=="Все"||row.UpdateState==Updates||(Updates=="Доступно обновление"&&row.HasUpdate)) && (Local=="Все"||row.HasLocal==(Local=="Есть IPA")) && (Account=="Все"||row.AccountLabel==Account) && (string.IsNullOrWhiteSpace(Query)||row.Name.Contains(Query.Trim(),StringComparison.CurrentCultureIgnoreCase)||row.BundleId.Contains(Query.Trim(),StringComparison.OrdinalIgnoreCase));
}

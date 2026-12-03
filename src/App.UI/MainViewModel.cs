using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using App.Core;
using App.Infrastructure;
using App.Updates;
using Microsoft.Win32;

namespace App.UI;

public sealed class RelayCommand(Action<object?> action, Func<bool>? enabled = null) : ICommand
{
    public bool CanExecute(object? p) => enabled?.Invoke() ?? true; public void Execute(object? p) => action(p);
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
}
public sealed partial class MainViewModel : Observable
{
    readonly Repository db = new(); readonly SecretStore secrets = new(); readonly ToolManager tools; readonly DeviceService deviceService; readonly StoreService store;
    readonly IStoreService libraryService;
    readonly HashSet<string> libraryAttempted = new(); string? pendingLibraryAccount;
    readonly List<ApplicationRecord> installed = new(), purchases = new(); List<ApplicationRecord> catalog = new();
    CancellationTokenSource? deviceReadCancellation;
    readonly CancellationTokenSource lifetime = new(); CancellationTokenSource? activeDownload; bool queueRunning, deviceScanned;
    readonly Dictionary<string, string> deviceAccountLinks;
    readonly UpdateClient updates=new();AvailableUpdate? availableUpdate;
    string updateStatus="Проверка обновлений ещё не выполнялась.",updateNotes="",newVersion="—";double updateProgress;
    public string CurrentVersion=>ProductVersion.Current;
    public string VersionCaption=>"Версия "+CurrentVersion+" · Bred Studio";
    public string UpdateStatus {get=>updateStatus;set=>Set(ref updateStatus,value);}
    public string UpdateNotes {get=>updateNotes;set=>Set(ref updateNotes,value);}
    public string NewVersion {get=>newVersion;set=>Set(ref newVersion,value);}
    public double UpdateProgress {get=>updateProgress;set=>Set(ref updateProgress,value);}
    public event Action? ExitForUpdate;
    string connectionSnapshot = "", accountDevice = ""; bool checkingConnection, updatingDevices; DateTime nextConnectionAttempt;
    public ObservableCollection<Account> Accounts { get; } = new(); public ObservableCollection<Device> Devices { get; } = new(); public ObservableCollection<ApplicationRecord> Local { get; } = new(); public ObservableCollection<Job> Jobs { get; } = new();
    public bool HasAccounts=>Accounts.Count>0;
    public bool HasNoAccounts=>!HasAccounts;
    public event Action? RequestAccountEntry;
    public List<ApplicationRecord> SelectedApps { get; set; } = new();
    public Job? SelectedJob { get; set; }
    public Func<string, bool, Task<string?>> Prompt { get; set; } = (_, _) => Task.FromResult<string?>(null);
    string page = "Главная", notice = "Подключите iPhone по USB или импортируйте локальный IPA.", query = "", folder = "", email = "", region = "", diagnostics = "", filter = "Все";
    bool busy; Account? account; Device? device;
    public MainViewModel(IStoreService? libraryService = null)
    {
        Accounts.CollectionChanged+=(_,_)=>{Changed(nameof(HasAccounts));Changed(nameof(HasNoAccounts));};
        tools = new(System.IO.Path.Combine(db.Root, "components")); var runner = new ProcessRunner(); deviceService = new(tools, runner); metadata = new(db.Root); store = new(tools, runner, secrets, db.Root, appMetadata: metadata);
        this.libraryService = libraryService ?? store;
        store.LoginStatus += message => Notice = message;
        var profiles = System.IO.Path.Combine(db.Root, "accounts"); if (System.IO.Directory.Exists(profiles)) foreach (var dir in System.IO.Directory.GetDirectories(profiles)) secrets.Seal(dir);
        foreach (var a in db.Read("accounts", new List<Account>())) Accounts.Add(a);
        account = Accounts.FirstOrDefault(x => x.Id == db.Read("active-account", "")) ?? Accounts.FirstOrDefault();
        if (account != null) region = account.Region;
        manualRegionCode = region;
        deviceAccountLinks = db.Read("device-account-links", new Dictionary<string, string>());
        folder = db.Read("folder", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iPhone App Manager", "IPA"));
        foreach (var a in db.Read("local", new List<ApplicationRecord>())) Local.Add(a);
        var restoredJobs = db.Read("jobs", new List<Job>()); QueueRecovery.Restore(restoredJobs); foreach (var j in restoredJobs) Jobs.Add(j);
        LoadPurchases(); Diagnostics = tools.Diagnose();
        Navigate = new RelayCommand(p => { Page = p?.ToString() ?? "Главная"; });
        AddAccount=new RelayCommand(_=>{Page="Настройки";Notice="Введите Apple ID и нажмите «Войти / добавить». После успешного входа аккаунт появится в списке для загрузки.";RequestAccountEntry?.Invoke();});
        Refresh = new RelayCommand(_ => _ = Run(RefreshCurrent), () => !Busy);
        Scan = new RelayCommand(_ => _ = Run(ScanDevice), () => !Busy);
        Import = new RelayCommand(_ => _ = Run(ImportFiles), () => !Busy);
        Setup = new RelayCommand(_ => _ = Run(async () => { Notice = "Загрузка и проверка компонентов…"; await tools.Setup(new Progress<double>(p => ActivityProgress = p), lifetime.Token); Diagnostics = tools.Diagnose(); Notice = "Компоненты проверены и подготовлены."; }), () => !Busy && !queueRunning);
        ApplyRegion = new RelayCommand(_ => { try { ApplyManualRegion(); } catch (Exception e) { Notice = SafeLog.Describe(e); } }, () => !Busy && !queueRunning);
        Login = new RelayCommand(_ => _ = Run(LoginAccount), () => !Busy && !queueRunning);
        Forget = new RelayCommand(_ => { var selected = ManagedAccount; if (selected != null) _ = Run(() => ForgetAccount(selected)); }, () => !Busy && !queueRunning && ManagedAccount != null && Accounts.Any(a => a.Id == ManagedAccount.Id));
        LinkAccount = new RelayCommand(_ => LinkCurrentAccount(), () => !Busy && !queueRunning && ActiveDevice != null && ActiveAccount != null);
        Download = new RelayCommand(_ => Enqueue(false)); Install = new RelayCommand(_ => Enqueue(true));
        CancelJob = new RelayCommand(_ => CancelSelected()); RetryJob = new RelayCommand(_ => RetrySelected());
        ChooseFolder = new RelayCommand(_ => { var d = new OpenFolderDialog { Title = "Папка хранения IPA" }; if (d.ShowDialog() == true) { Folder = d.FolderName; SaveSettings(); } }, () => !queueRunning);
        Save = new RelayCommand(_ => { SaveSettings(); Notice = "Настройки сохранены."; });
        Theme = new RelayCommand(_ => ToggleTheme()); Export = new RelayCommand(_ => ExportDiagnostics());
        CheckUpdates=new RelayCommand(_=>_=Run(CheckForUpdates),()=>!Busy&&!queueRunning);
        InstallUpdate=new RelayCommand(_=>_=Run(PrepareUpdate),()=>!Busy&&!queueRunning&&availableUpdate!=null);
        InitializeManagement();
    }
    public ICommand Navigate { get; }
    public ICommand AddAccount {get;}
    public ICommand Refresh { get; }
    public ICommand Scan { get; }
    public ICommand Import { get; }
    public ICommand Setup { get; }
    public ICommand Login { get; }
    public ICommand ApplyRegion { get; }
    public ICommand Forget { get; }
    public ICommand LinkAccount { get; }
    public ICommand Download { get; }
    public ICommand Install { get; }
    public ICommand CancelJob { get; }
    public ICommand RetryJob { get; }
    public ICommand ChooseFolder { get; }
    public ICommand Save { get; }
    public ICommand Theme { get; }
    public ICommand Export { get; }
    public ICommand CheckUpdates {get;}
    public ICommand InstallUpdate {get;}
    public async Task CheckForUpdates() {
        UpdateStatus="Проверяется GitHub Releases…";
        UpdateCheck result;try{result=await updates.Check(lifetime.Token);}catch(OperationCanceledException){return;}availableUpdate=result.Update;UpdateStatus=result.Message;NewVersion=result.Update?.Manifest.Version??"—";UpdateNotes=result.Update?.Notes??"";
        if(result.Update!=null)Notice=result.Message+" Откройте настройки для установки.";CommandManager.InvalidateRequerySuggested();
    }
    async Task PrepareUpdate() {
        if(availableUpdate==null||queueRunning)return;
        UpdateStatus="Скачивание и проверка подписи обновления…";UpdateProgress=0;
        var prepared=await updates.Download(availableUpdate,db.Root,AppContext.BaseDirectory,new Progress<double>(p=>UpdateProgress=p),lifetime.Token);
        var process=System.Diagnostics.Process.GetCurrentProcess();
        var start=new System.Diagnostics.ProcessStartInfo(System.IO.Path.Combine(prepared.Directory,ReleaseManifest.Updater)){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=prepared.Directory};
        foreach(var arg in new[]{prepared.Directory,prepared.Target,process.Id.ToString(),process.StartTime.ToUniversalTime().Ticks.ToString()})start.ArgumentList.Add(arg);
        _=System.Diagnostics.Process.Start(start)??throw new ManagerException("Не удалось запустить помощник обновления.");
        UpdateStatus="Обновление проверено. Программа закроется и запустится снова.";ExitForUpdate?.Invoke();
    }
    public string Page { get => page; set { if (Set(ref page, value)) { SelectedApps.Clear(); Query = ""; Filter = "Все"; foreach (var n in new[] { nameof(IsHome), nameof(IsList), nameof(IsQueue), nameof(IsSettings), nameof(IsSearch), nameof(IsPurchases), nameof(Title), nameof(Subtitle), nameof(VisibleApps), nameof(EmptyText), nameof(QueryHint), nameof(RefreshCaption) }) Changed(n); RequestLibraryRefresh(); ResetFilters?.Execute(null); RefreshRows(); } } }
    public string Title => Page switch { "Главная"=>"Обзор", "IPA-файлы"=>"Локальные IPA", "Библиотека Apple ID"=>"Библиотека приложений", "Загрузки"=>"Загрузки и очередь", _=>Page };
    public string Subtitle => Page switch { "Главная" => "Ваши приложения. Ваш iPhone. Всё в одном месте.", "Библиотека Apple ID" => "История приложений выбранного Apple ID на всех его устройствах. Загружается автоматически.", "IPA-файлы" => "Локальные пакеты и последовательная установка на устройство.", "Загрузки" => "Очередь сохраняется при закрытии программы.", "Настройки" => "Аккаунты, хранилище и состояние компонентов.", "Поиск в App Store" => "Каталог Apple. Наличие в поиске не подтверждает право загрузки.", _ => "Данные последнего успешного сканирования iPhone." };
    public bool IsHome => Page == "Главная"; public bool IsQueue => Page == "Загрузки"; public bool IsSettings => Page == "Настройки"; public bool IsList => !IsHome && !IsQueue && !IsSettings; public bool IsSearch => Page == "Поиск в App Store"; public bool IsPurchases => Page == "Библиотека Apple ID";
    public bool Busy { get => busy; set { Set(ref busy, value); CommandManager.InvalidateRequerySuggested(); } }
    public string Notice { get => notice; set {if(Set(ref notice,value)){NoticeKind="Информация";}} }
    string noticeKind="Информация";
    public string NoticeKind {get=>noticeKind;private set{if(Set(ref noticeKind,value))Changed(nameof(NoticeIcon));}}
    public string NoticeIcon=>NoticeKind=="Ошибка"?"M3,3 L13,13 M13,3 L3,13":NoticeKind=="Предупреждение"?"M8,1 L15,14 1,14 Z M8,5 L8,9 M8,11 L8,12":NoticeKind=="Успех"?"M2,8 L6,12 14,3":"M8,2 L8,3 M8,6 L8,13";
    double activityProgress; public double ActivityProgress { get => activityProgress; set => Set(ref activityProgress, value); }
    public string Query { get => query; set { Set(ref query, value); Changed(nameof(VisibleApps)); Changed(nameof(EmptyText)); Changed(nameof(HasNoQuery)); RefreshRows(); } }
    public bool HasNoQuery => string.IsNullOrWhiteSpace(Query);
    public string QueryHint => IsPurchases ? "Фильтр по названию в моей библиотеке" : IsSearch ? "Название для поиска во всём App Store" : "Фильтр по названию или Bundle ID";
    public string RefreshCaption => IsSearch ? "Найти в App Store" : "↻  Обновить список";
    public string Filter { get => filter; set { Set(ref filter, value); Changed(nameof(VisibleApps)); Changed(nameof(EmptyText)); } }
    public string[] Filters => ["Все", "Отсутствует на iPhone", "Установлено", "Доступно обновление", "Не сопоставлено"];
    public string Folder { get => folder; set => Set(ref folder, value); }
    public string Email { get => email; set => Set(ref email, value); }
    public string Region { get => region; private set { if (Set(ref region, value)) Changed(nameof(RegionStatus)); } }
    string manualRegionCode = "";
    public string ManualRegionCode { get => manualRegionCode; set => Set(ref manualRegionCode, value); }
    public string RegionStatus => Region.Length == 0 ? "Регион определится при входе. Если Apple его не сообщит, укажите вручную." : "Регион магазина: " + Region.ToUpperInvariant();
    void SaveAccount(Account updated)
    {
        var keepManagementSelection = ManagedAccount?.Id == updated.Id;
        var previous = Accounts.FirstOrDefault(x => x.Id == updated.Id);
        if (previous == null) Accounts.Add(updated); else Accounts[Accounts.IndexOf(previous)] = updated;
        db.Write("accounts", Accounts.ToList()); ActiveAccount = updated;
        if (keepManagementSelection) ManagedAccount = updated;
    }
    void ApplyManualRegion()
    {
        var code = ManualRegionCode.Trim().ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, @"^[a-z]{2}$")) throw new ManagerException("Введите код страны двумя латинскими буквами, например ru, us или tr.");
        if (ActiveAccount is { } current) SaveAccount(current with { Region = code }); else Region = code;
        ManualRegionCode = code; ScheduleMetadata(); Notice = "Регион каталога сохранён: " + code.ToUpperInvariant() + ".";
    }
    public string Diagnostics { get => diagnostics; set => Set(ref diagnostics, value); }
    public string ErrorLog => File.Exists(System.IO.Path.Combine(db.Root, "events.log")) ? string.Join(Environment.NewLine, File.ReadLines(System.IO.Path.Combine(db.Root, "events.log")).TakeLast(40)) : "Ошибок пока не зарегистрировано.";
    Account? managedAccount;
    public Account? ManagedAccount { get => managedAccount; set { if (Set(ref managedAccount, value)) { Changed(nameof(ForgetTargetCaption)); CommandManager.InvalidateRequerySuggested(); } } }
    public string ForgetTargetCaption => ManagedAccount is { } selected ? "Выбран для выхода: " + selected.Label : "Выберите аккаунт в списке для выхода.";
    public bool NoActiveAccount => ActiveAccount == null;
    public Account? ActiveAccount { get => account; set { if (Set(ref account, value)) { db.Write("active-account", value?.Id ?? ""); Changed(nameof(NoActiveAccount)); Region = value?.Region ?? ""; ManualRegionCode = Region; if (IsPurchases) { Query = ""; Filter = "Все"; } ResetFilters?.Execute(null); LoadPurchases(); if (IsPurchases) RequestLibraryRefresh(); else if (!Busy) _ = Run(RestoreLibraryIcons); ScheduleMetadata(); } } }
    public Device? ActiveDevice { get => device; set { if (updatingDevices && value == null) return; if (Set(ref device, value)) { deviceReadCancellation?.Cancel(); installed.Clear(); deviceScanned = false; ApplyDeviceAccount(); RefreshMatch(); DeviceChanged(); metadataCancellation?.Cancel(); if (value != null && !Busy) _ = Run(ReadDeviceApps); } } }
    public string DeviceAccountText => ActiveDevice == null ? "Apple ID: подключите iPhone." : ActiveDevice.StoreAppleId.Length > 0 ? $"Apple ID App Store по USB: {ActiveDevice.StoreAppleId}. Вход выполняется отдельно." : LinkedAccount() is { } a ? $"Apple ID по USB недоступен. Сохранённая привязка: {a.Label}." : "iPhone не предоставил Apple ID по USB. Войдите в настройках и свяжите аккаунт с iPhone.";
    string DeviceKey(Device d) => System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(d.Id)));
    Account? LinkedAccount() => ActiveDevice is { } d && deviceAccountLinks.TryGetValue(DeviceKey(d), out var id) ? Accounts.FirstOrDefault(a => a.Id == id) : null;
    void ApplyDeviceAccount()
    {
        if (ActiveDevice is not { } d) { accountDevice = ""; return; }
        var identity = d.Id + "|" + d.StoreAppleId; if (accountDevice == identity) return; accountDevice = identity;
        deviceAccountLinks.TryGetValue(DeviceKey(d), out var linked);
        var selected = DeviceAccounts.Select(d, Accounts, linked);
        ActiveAccount = selected; Email = selected?.Label ?? d.StoreAppleId;
    }
    void LinkCurrentAccount()
    {
        if (ActiveDevice is not { } d || ActiveAccount is not { } a) return;
        deviceAccountLinks[DeviceKey(d)] = a.Id; db.Write("device-account-links", deviceAccountLinks); Email = a.Label; Changed(nameof(DeviceAccountText));
        Notice = "Аккаунт связан с этим iPhone. При следующем подключении он будет выбран автоматически; iCloud не изменяется.";
    }
    public string DeviceName => ActiveDevice?.Name ?? "iPhone не подключён";
    public string DeviceDetail => ActiveDevice is { } d ? $"{d.ModelName}   ·   iOS {d.IOS}   ·   USB" : "Подключите устройство кабелем, разблокируйте экран и подтвердите «Доверять».";
    public string Memory => ActiveDevice?.StorageText ?? "Объём памяти пока неизвестен";
    public string Connection => ActiveDevice == null ? "Ожидание устройства" : "Устройство обнаружено";
    public string AppCount => deviceScanned ? installed.Count.ToString() : "—";
    public string LocalCount => Local.Count.ToString(); public string PurchaseCount => purchases.Count.ToString();
    public string EmptyText => ApplicationRows.Count > 0 ? "" : IsUpdates ? UpdatesEmptyText : IsInstalled&&ActiveDevice==null ? "Подключите iPhone и дождитесь чтения установленных приложений." : IsSearch ? "Введите название и нажмите «Найти в App Store». Это отдельный глобальный каталог Apple." : IsLocal ? "Подходящих IPA нет. Перетащите файлы в окно или нажмите Ctrl+O." : IsPurchases ? ActiveAccount == null ? "Добавьте Apple ID в настройках, чтобы загрузить историю приложений." : Busy ? "Загружается история приложений Apple ID…" : !HasNoQuery ? "В вашей библиотеке нет приложений с таким названием." : "История пока пуста или недоступна. Нажмите «Обновить список», чтобы повторить запрос." : "Нет данных для отображения. Обновите список, измените фильтр или импортируйте IPA.";
    public List<ApplicationRecord> VisibleApps
    {
        get { IEnumerable<ApplicationRecord> source = Page switch { "IPA-файлы" => Local, "Библиотека Apple ID" => purchases, "Поиск в App Store" => catalog, _ => installed }; return source.Where(a => (Filter == "Все" || a.Status == Filter) && (a.Name.Contains(Query.Trim(), StringComparison.CurrentCultureIgnoreCase) || !IsPurchases && (a.BundleId.Contains(Query.Trim(), StringComparison.OrdinalIgnoreCase) || a.Artist.Contains(Query.Trim(), StringComparison.CurrentCultureIgnoreCase) || a.StoreId.Contains(Query.Trim())))).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); }
    }
    void DeviceChanged() { foreach (var n in new[] { nameof(DeviceName), nameof(DeviceDetail), nameof(Memory), nameof(Connection), nameof(AppCount), nameof(DeviceAccountText) }) Changed(n); }
    void DataChanged() { Changed(nameof(VisibleApps)); Changed(nameof(EmptyText)); Changed(nameof(LocalCount)); Changed(nameof(PurchaseCount)); DeviceChanged(); RefreshRows(); }
    void LoadPurchases() { purchases.Clear(); if (account != null && db.Read("purchases-source-" + account.Id, 0) == 2) purchases.AddRange(db.Read("purchases-" + account.Id, new List<ApplicationRecord>())); RefreshMatch(); }
    void RefreshMatch() { Versions.Match(purchases, deviceScanned ? installed : null); DataChanged(); }
    async Task Run(Func<Task> action) { if (Busy) return; Busy = true; ActivityProgress = 0; try { await action(); } catch (Exception e) { Notice = SafeLog.Describe(e); NoticeKind="Ошибка"; SafeLog.Append(db.Root, Notice); } finally { Busy = false; Changed(nameof(ErrorLog)); Changed(nameof(EmptyText)); TryRefreshLibrary(); } }
    void RequestLibraryRefresh()
    {
        if (!IsPurchases) return;
        if (ActiveAccount is not { } selected) { Notice = "Добавьте Apple ID для автоматической загрузки истории приложений."; return; }
        if (libraryAttempted.Contains(selected.Id)) return;
        pendingLibraryAccount = selected.Id; TryRefreshLibrary();
    }
    void TryRefreshLibrary()
    {
        if (Busy || queueRunning || !IsPurchases || pendingLibraryAccount == null || lifetime.IsCancellationRequested) return;
        var id = pendingLibraryAccount; pendingLibraryAccount = null;
        if (ActiveAccount is not { } selected || selected.Id != id) return;
        libraryAttempted.Add(id); _ = Run(() => RefreshPurchases(selected));
    }
    async Task RefreshPurchases(Account selected)
    {
        libraryAttempted.Add(selected.Id);
        Notice = "Получаю историю приложений Apple ID за все годы…"; Changed(nameof(EmptyText));
        var list = await libraryService.Purchases(selected, lifetime.Token);
        db.Write("purchases-" + selected.Id, list); db.Write("purchases-source-" + selected.Id, 2);
        if (ActiveAccount?.Id != selected.Id) return;
        purchases.Clear(); purchases.AddRange(list); RefreshMatch();
        _ = CheckAppMetadata(false);
        Notice = $"История Apple ID загружена: {list.Count} приложений. Полнота зависит от ответа Apple; это история аккаунта на всех его устройствах.";
    }
    public Task Start() => Run(async () => { Diagnostics = tools.Diagnose(); try { tools.Find("idevice_id"); await ScanDevice(); } catch (ManagerException) { Notice = "Первый запуск: нажмите «Подготовить компоненты» на главной странице. Локальные IPA можно импортировать сразу."; } await RestoreLibraryIcons(); });
    async Task RestoreLibraryIcons()
    {
        var saved = ActiveAccount; var library = purchases.ToList();
        await store.FillIcons(library.Concat(Local).ToList(), Region, lifetime.Token);
        if (saved != null && db.Read("purchases-source-" + saved.Id, 0) == 2) db.Write("purchases-" + saved.Id, library); db.Write("local", Local.ToList());
    }
    async Task ScanDevice()
    {
        var list = await deviceService.Scan(lifetime.Token); var id = ActiveDevice?.Id;
        // Clearing the collection resets ComboBox selection; retain the identity for account matching.
        var selected = list.FirstOrDefault(d => d.Id == id) ?? list.FirstOrDefault();
        updatingDevices = true; try { Devices.Clear(); foreach (var d in list) Devices.Add(d); } finally { updatingDevices = false; }
        ActiveDevice = selected;
        connectionSnapshot = string.Join(';', list.Select(d => d.Id).Order());
        if (ActiveDevice != null) await ReadDeviceApps(); else { installed.Clear(); deviceScanned = false; RefreshMatch(); Notice = "iPhone не найден. Проверьте кабель, драйвер Apple и доверие на телефоне."; }
    }
    async Task ReadDeviceApps()
    {
        if (ActiveDevice is not { } selected) return;
        deviceReadCancellation?.Cancel(); deviceReadCancellation?.Dispose(); deviceReadCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var apps = await deviceService.Apps(selected, deviceReadCancellation.Token); if (ActiveDevice?.Id != selected.Id) return;
        installed.Clear(); installed.AddRange(apps); deviceScanned = true; RefreshMatch(); _ = CheckAppMetadata(false,true);
        Notice = $"Сканирование завершено: приложений — {installed.Count}. Загружаются иконки…";
        var icons = await store.FillIcons(installed, Region, lifetime.Token);
        if (ActiveDevice?.Id != selected.Id) return;
        Notice = $"Приложений — {installed.Count}, иконок — {icons}. {DeviceAccountText}";
    }
    public async Task CheckConnections()
    {
        if (checkingConnection || lifetime.IsCancellationRequested || DateTime.UtcNow < nextConnectionAttempt) return;
        checkingConnection = true;
        try
        {
            var ids = await deviceService.ConnectedIds(lifetime.Token);
            if (ActiveDevice is { } current && !ids.Contains(current.Id)) { deviceReadCancellation?.Cancel(); metadataCancellation?.Cancel(); ActiveDevice=null; installed.Clear(); deviceScanned=false; RefreshMatch(); Notice="iPhone отключён. Незавершённая проверка отменена."; }
            if (Busy || queueRunning || lifetime.IsCancellationRequested) return;
            if (string.Join(';', ids) != connectionSnapshot || ids.Length > 0 && !deviceScanned) { nextConnectionAttempt = DateTime.UtcNow.AddSeconds(10); await Run(ScanDevice); }
        }
        catch (Exception e) when (e is ManagerException or OperationCanceledException or System.ComponentModel.Win32Exception) { nextConnectionAttempt = DateTime.UtcNow.AddSeconds(10); }
        finally { checkingConnection = false; }
    }
    async Task RefreshCurrent() { if (IsUpdates) { await CheckAppMetadata(true); } else if (IsPurchases) { var selected = ActiveAccount ?? throw new ManagerException("Добавьте Apple ID в настройках."); await RefreshPurchases(selected); } else if (IsSearch) { catalog = (await store.Search(Query, Region, lifetime.Token)).ToList(); DataChanged(); _ = CheckAppMetadata(false); Notice = $"Apple вернула результатов: {catalog.Count}."; } else if (IsSettings) { Diagnostics = tools.Diagnose(); Notice = "Диагностика обновлена."; } else if (Page == "IPA-файлы") { foreach (var a in Local) a.Status = File.Exists(a.Path) ? "Локальный IPA" : "Файл не найден"; await store.FillIcons(Local.ToList(), Region, lifetime.Token); db.Write("local", Local.ToList()); DataChanged(); } else await ScanDevice(); }
    async Task ImportFiles() { var picker = new OpenFileDialog { Filter = "Приложения iPhone (*.ipa)|*.ipa", Multiselect = true }; if (picker.ShowDialog() != true) return; int success = 0; var errors = new List<string>(); foreach (var path in picker.FileNames) { try { var app = await Task.Run(() => IpaPackages.Import(path, Folder)); if (!Local.Any(x => x.Path == app.Path)) Local.Add(app); success++; } catch (Exception e) { errors.Add(SafeLog.Describe(e)); } } await store.FillIcons(Local.ToList(), Region, lifetime.Token); db.Write("local", Local.ToList()); Page = "IPA-файлы"; DataChanged(); Notice = $"Обработано IPA: {success}." + (errors.Count > 0 ? " Ошибок: " + errors.Count + ". " + errors[0] : ""); }
    async Task LoginAccount()
    {
        var address = Email.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(address, @"^[^\s@/\\]+@[^\s@/\\]+\.[^\s@/\\]+$")) throw new ManagerException("Введите адрес Apple ID.");
        var saved = Accounts.FirstOrDefault(x => x.Label.Equals(address, StringComparison.OrdinalIgnoreCase)) ?? new Account(Guid.NewGuid().ToString("N"), address, "");
        var authenticated = await store.Login(saved, title => Prompt(title, true), lifetime.Token);
        libraryAttempted.Remove(authenticated.Id);
        SaveAccount(authenticated);
        if (ActiveDevice != null) LinkCurrentAccount();
        Notice = Region.Length > 0 ? "Apple ID авторизован. Регион магазина: " + Region.ToUpperInvariant() + "." : "Apple ID авторизован. Apple не сообщила регион: для поиска укажите его в «Указать регион вручную».";
    }
    async Task ForgetAccount(Account selected)
    {
        var target = Accounts.FirstOrDefault(a => a.Id == selected.Id) ?? throw new ManagerException("Выбранный аккаунт уже удалён.");
        Notice = "Выполняю выход из " + target.Label + "…";
        await libraryService.Forget(target);
        Accounts.Remove(target);
        if (ActiveAccount?.Id == target.Id) ActiveAccount = null;
        if (ManagedAccount?.Id == target.Id) ManagedAccount = null;
        foreach (var key in deviceAccountLinks.Where(x => x.Value == target.Id).Select(x => x.Key).ToList()) deviceAccountLinks.Remove(key);
        db.Write("device-account-links", deviceAccountLinks); Changed(nameof(DeviceAccountText));
        db.Delete("purchases-" + target.Id); db.Delete("purchases-source-" + target.Id);
        libraryAttempted.Remove(target.Id); if (pendingLibraryAccount == target.Id) pendingLibraryAccount = null;
        db.Write("accounts", Accounts.ToList());
        if (Email.Trim().Equals(target.Label, StringComparison.OrdinalIgnoreCase)) Email = "";
        Notice = "Выполнен выход из " + target.Label + ". Локальные IPA сохранены.";
    }
    void SaveSettings() { db.Write("folder", Folder); }
    void Enqueue(bool install)
    {
        try
        {
            if (Busy) throw new ManagerException("Дождитесь завершения текущей операции.");
            if (SelectedApps.Count == 0) throw new ManagerException("Выберите одно или несколько приложений в таблице (Ctrl / Shift).");
            if (install && ActiveDevice == null) throw new ManagerException("Сначала подключите и просканируйте iPhone.");
            var pending = new List<Job>();
            foreach (var selected in SelectedApps.ToList())
            {
                var app = selected;
                if (!install && app.Path.Length > 0) continue;
                if (install && app.Path.Length == 0 && app.StoreId.Length == 0)
                    app = Local.FirstOrDefault(x => x.BundleId == selected.BundleId && x.Version == selected.Version && File.Exists(x.Path)) ?? throw new ManagerException("Для этого приложения сначала импортируйте соответствующий IPA или найдите его в библиотеке Apple ID.");
                if (app.Path.Length == 0 && ActiveAccount == null) throw new ManagerException("Выберите аккаунт для получения IPA.");
                if (app.Path.Length == 0 && app.StoreId.Length == 0) throw new ManagerException("Для загрузки нужен App Store ID выбранного приложения.");
                pending.Add(new() { Kind = install ? "Установка" : "Загрузка", App = app, AccountId = app.Path.Length > 0 ? app.AccountId : ActiveAccount!.Id, DeviceId = install ? ActiveDevice!.Id : "" });
            }
            if (pending.Count == 0) throw new ManagerException("Выбранные IPA уже находятся в локальном хранилище.");
            foreach (var job in pending) Jobs.Add(job);
            PersistJobs(); Page = "Загрузки"; _ = ProcessQueue();
        }
        catch (Exception e) { Notice = SafeLog.Describe(e); }
    }
    void PersistJobs() => db.Write("jobs", Jobs.ToList());
    async Task ProcessQueue()
    {
        if (queueRunning) return; queueRunning = true; var batch=Jobs.Where(j=>j.Status=="В очереди").ToList(); CommandManager.InvalidateRequerySuggested(); try
        {
            while (Jobs.FirstOrDefault(j => j.Status == "В очереди") is { } job)
            {
                if(!batch.Contains(job))batch.Add(job); if (job.CancelRequested) { job.Status = "Отменено"; PersistJobs(); continue; }
                job.Status = "Выполняется"; job.Progress = 0; PersistJobs(); try
                {
                    var app = job.App; if (string.IsNullOrEmpty(app.Path)) { var a = Accounts.FirstOrDefault(x => x.Id == job.AccountId) ?? throw new ManagerException("Аккаунт удалён. Создайте задание с другим Apple ID."); activeDownload = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); app = await store.Download(a, app, Folder, new Progress<double>(p => job.Progress = p), activeDownload.Token); activeDownload.Dispose(); activeDownload = null; if (!Local.Any(x => x.Path == app.Path)) Local.Add(app); db.Write("local", Local.ToList()); job.App = app; }
                    if (job.CancelRequested) { job.Status = "Отменено"; job.Detail = "Загрузка завершена; установка отменена до передачи пакета устройству."; continue; }
                    if (job.Kind == "Установка") { var d = (await deviceService.Scan(lifetime.Token)).FirstOrDefault(x => x.Id == job.DeviceId) ?? throw new ManagerException("Выбранный iPhone отключён. Подключите тот же телефон и повторите."); job.Detail = "Установка: отмена применится после безопасного завершения. Не отключайте USB."; await deviceService.Install(d, app, new Progress<double>(p => job.Progress = p)); job.Detail = "Наличие и версия подтверждены повторным чтением устройства. Запуск приложения проверьте на iPhone."; } else job.Detail = "IPA проверен и сохранён в локальной библиотеке."; job.Progress = 100; if(job.Kind=="Установка"&&ActiveDevice?.Id==job.DeviceId){var current=await deviceService.Apps(ActiveDevice,lifetime.Token);installed.Clear();installed.AddRange(current);deviceScanned=true;RefreshMatch();_=CheckAppMetadata(true);} job.Status="Завершено";
                }
                catch (OperationCanceledException) { job.Status = "Отменено"; job.Detail = "Частичная загрузка удалена. При повторе загрузка начнётся заново."; }
                catch (Exception e) { job.Status = "Ошибка"; job.Detail = SafeLog.Describe(e); SafeLog.Append(db.Root, job.Detail); }
                finally { activeDownload?.Dispose(); activeDownload = null; PersistJobs(); DataChanged(); }
                Notice = $"{job.Name}: {job.Status}. {job.Detail}"; NoticeKind=job.Status=="Завершено"?"Успех":job.Status=="Ошибка"?"Ошибка":"Информация";
            }
        }
        finally { queueRunning = false; if(batch.Count>0){Notice=$"Очередь завершена. Успешно: {batch.Count(j=>j.Status=="Завершено")}; ошибок: {batch.Count(j=>j.Status=="Ошибка")}; отменено: {batch.Count(j=>j.Status=="Отменено")}.";NoticeKind=batch.Any(j=>j.Status=="Ошибка")?"Ошибка":"Успех";} CommandManager.InvalidateRequerySuggested(); TryRefreshLibrary(); }
    }
    void CancelSelected() { if (SelectedJob is not { } j) return; if (j.Status == "В очереди") { j.Status = "Отменено"; } else if (j.Status == "Выполняется") { j.CancelRequested = true; activeDownload?.Cancel(); j.Detail = activeDownload != null ? "Отмена загрузки…" : "Установка завершится безопасно; следующие действия отменены."; } PersistJobs(); }
    void RetrySelected() { if (Busy) { Notice = "Дождитесь завершения текущей операции."; return; } if (SelectedJob is not { } j || j.Status is "В очереди" or "Выполняется" or "Завершено") return; j.Status = "В очереди"; j.Detail = ""; j.Progress = 0; j.CancelRequested = false; PersistJobs(); _ = ProcessQueue(); }
    void ExportDiagnostics() { var d = new SaveFileDialog { Filter = "Текстовый отчёт|*.txt", FileName = "iPhoneAppManager_diagnostics.txt" }; if (d.ShowDialog() != true) return; File.WriteAllText(d.FileName, "iPhone App Manager "+ProductVersion.Current+"\n" + tools.Diagnose() + "\nАппаратные операции и Apple ID требуют проверки пользователем.\n"); Notice = "Обезличенный отчёт сохранён."; }
    void ToggleTheme() { SelectedTheme = SelectedTheme == "Тёмная" ? "Светлая" : "Тёмная"; }
    public bool CanClose() { if (queueRunning) { Notice = "Очередь ещё работает. Отмените ожидающие задания и дождитесь завершения текущей установки."; return false; } return true; }
    public void Shutdown() { deviceReadCancellation?.Cancel(); deviceReadCancellation?.Dispose(); metadataCancellation?.Cancel(); metadataCancellation?.Dispose(); lifetime.Cancel(); PersistJobs(); db.Dispose(); lifetime.Dispose(); }
}







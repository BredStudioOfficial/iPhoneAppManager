using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using App.Core;
using App.Infrastructure;
namespace App.UI;
public sealed partial class MainViewModel
{
    AppMetadataService metadata=null!;
    CancellationTokenSource? metadataCancellation;
    DateTime nextMetadataCheck=DateTime.MinValue;
    bool metadataChecking;
    string metadataStatus="Метаданные ещё не проверялись.",lastMetadataCheck="Ещё не проверялись";
    List<AppRow> rows=new(),installedRows=new();
    Dictionary<string,ApplicationRecord> installedByBundle=new(),installedByStore=new(),localByIdentity=new();
    void IndexApplications(){installedByBundle=installed.Where(a=>a.BundleId.Length>0).DistinctBy(a=>a.BundleId).ToDictionary(a=>a.BundleId);installedByStore=installed.Where(a=>a.StoreId.Length>0).DistinctBy(a=>a.StoreId).ToDictionary(a=>a.StoreId);localByIdentity=Local.Where(a=>File.Exists(a.Path)).OrderByDescending(a=>a.Version,new NumericStringComparer()).SelectMany(a=>new[]{("bundle:"+a.BundleId,a),("id:"+a.StoreId,a)}).Where(x=>x.Item1!="bundle:"&&x.Item1!="id:").DistinctBy(x=>x.Item1).ToDictionary(x=>x.Item1,x=>x.a);}

    public List<AppRow> ApplicationRows=>rows;
    public bool IsUpdates=>Page=="Обновление приложений";
    public bool IsInstalled=>Page=="Установленные приложения";
    public bool IsLocal=>Page=="IPA-файлы";
    public bool IsMetadataChecking=>metadataChecking;
    public string MetadataStatus=>metadataStatus;
    public string LastMetadataCheck=>lastMetadataCheck;
    public string CheckRegion=>Region.Length>0?Region.ToUpperInvariant():"не задан — укажите регион в настройках";
    public int UpdatesCount=>AllRows().Count(r=>r.HasUpdate);
    public int InstallableUpdatesCount=>AllRows().Count(r=>r.CanBulkUpdate);
    public string UpdatesCaption=>"Обновление приложений";
    public string UpdatesEmptyText=>ActiveDevice==null?"Подключите iPhone для проверки обновлений.":metadataChecking?"Проверяю доступные версии…":AllRows().Any(r=>r.Metadata?.Availability==StoreAvailability.Failed)?"Часть приложений не удалось проверить. Повторите проверку позже.":UpdatesCount==0?"Обновления не найдены в доступных метаданных.":InstallableUpdatesCount==0?"Новые версии найдены, но сейчас нет доступных совместимых источников установки.":"";
    public string DeviceUsed=>ActiveDevice is {Total:>0,Free:>=0} d?$"{(d.Total-d.Free)/1_000_000_000d:N2} ГБ занято":"Занятое место неизвестно";
    public double StoragePercent=>ActiveDevice is {Total:>0,Free:>=0} d?Math.Clamp((d.Total-d.Free)*100d/d.Total,0,100):0;
    public string DevicesSummary=>ActiveDevice?.ModelName??"Подключите iPhone";
    public string[] ThemeModes=>["Светлая","Тёмная","Системная"];
    string selectedTheme="Системная";
    public string SelectedTheme {get=>selectedTheme;set{if(Set(ref selectedTheme,value)){db.Write("theme-mode",value);ThemeManager.Apply(value);}}}
    bool periodicChecks=true;
    public bool PeriodicChecks {get=>periodicChecks;set{if(Set(ref periodicChecks,value))db.Write("periodic-checks",value);}}
    public ICommand Donate {get;private set;}=null!;
    public ICommand ResetFilters {get;private set;}=null!;
    public ICommand CheckApplications {get;private set;}=null!;
    public ICommand ActOnApp {get;private set;}=null!;
    public ICommand UpdateAll {get;private set;}=null!;
    public ICommand CancelWaiting {get;private set;}=null!;
    public Func<string,Task<bool>> Confirm {get;set;}=_=>Task.FromResult(false);
    public string[] InstallationFilters=>["Все","Установлено","Не установлено"];
    public string[] AvailabilityFilters=>["Все","Доступно","Недоступно в регионе","Не найдено","Неизвестно"];
    public string[] CompatibilityFilters=>["Все","Совместимо","Несовместимо","Неизвестно"];
    public string[] UpdateFilters=>["Все","Доступно обновление","Актуальная версия","Не удалось проверить"];
    public string[] LocalFilters=>["Все","Есть IPA","Нет IPA"];
    public string[] AccountFilters=>new[]{"Все"}.Concat(Accounts.Select(a=>a.Label)).ToArray();
    string installationFilter="Все",availabilityFilter="Все",compatibilityFilter="Все",updateFilter="Все",localFilter="Все",accountFilter="Все";
    public string InstallationFilter {get=>installationFilter;set{if(Set(ref installationFilter,value))RefreshRows();}}
    public string AvailabilityFilter {get=>availabilityFilter;set{if(Set(ref availabilityFilter,value))RefreshRows();}}
    public string CompatibilityFilter {get=>compatibilityFilter;set{if(Set(ref compatibilityFilter,value))RefreshRows();}}
    public string UpdateFilter {get=>updateFilter;set{if(Set(ref updateFilter,value))RefreshRows();}}
    public string LocalFilter {get=>localFilter;set{if(Set(ref localFilter,value))RefreshRows();}}
    public string AccountFilter {get=>accountFilter;set{if(Set(ref accountFilter,value))RefreshRows();}}
    public string[] SortFields=>["Название","Установленная версия","Доступная версия","Минимальная iOS","App Store","Установка","Обновление","Размер","Разработчик","Дата версии","Apple ID"];
    static readonly string[] SortKeys=["Name","InstalledVersion","AvailableVersion","MinimumText","Availability","Installation","UpdateState","SizeText","Artist","ReleaseDate","AccountLabel"];
    public string SortField {get=>SortFields[Math.Max(0,Array.IndexOf(SortKeys,SortColumn))];set{var index=Array.IndexOf(SortFields,value);if(index<0)return;SortColumn=SortKeys[index];db.Write("sort-column",SortColumn);Changed();RefreshRows();}}
    public ICommand ReverseSort {get;private set;}=null!;
    public string SortDirectionText=>SortDescending?"По убыванию":"По возрастанию";
    public string SortColumn {get;private set;}="Name";
    public bool SortDescending {get;private set;}
    public double QueueProgress=>Jobs.Count(j=>j.Status is "В очереди" or "Выполняется" or "Завершено")==0?0:Jobs.Where(j=>j.Status is "В очереди" or "Выполняется" or "Завершено").Average(j=>j.Progress);
    void InitializeManagement(){
        metadata??=new(db.Root);selectedTheme=db.Read("theme-mode",db.Read<bool?>("light-theme",null) is { } old?(old?"Светлая":"Тёмная"):"Системная");ThemeManager.Apply(selectedTheme);periodicChecks=db.Read("periodic-checks",true);
        SortColumn=db.Read("sort-column","Name");SortDescending=db.Read("sort-descending",false);
        Donate=new RelayCommand(_=>{try{Process.Start(new ProcessStartInfo(ProductLinks.DonationUrl){UseShellExecute=true});}catch(Exception e)when(e is System.ComponentModel.Win32Exception or InvalidOperationException){Notice="Не удалось открыть браузер. Повторите попытку.";}},()=>Uri.TryCreate(ProductLinks.DonationUrl,UriKind.Absolute,out var uri)&&uri.Scheme=="https");
        ReverseSort=new RelayCommand(_=>SortRows(SortColumn));
        ResetFilters=new RelayCommand(_=>{installationFilter=availabilityFilter=compatibilityFilter=updateFilter=localFilter=accountFilter="Все";Query="";foreach(var n in new[]{nameof(InstallationFilter),nameof(AvailabilityFilter),nameof(CompatibilityFilter),nameof(UpdateFilter),nameof(LocalFilter),nameof(AccountFilter)})Changed(n);RefreshRows();});
        CheckApplications=new RelayCommand(_=>_=CheckAppMetadata(true),()=>!metadataChecking);
        ActOnApp=new RelayCommand(p=>{if(p is AppRow row)_=PerformRowAction(row);});
        UpdateAll=new RelayCommand(_=>_=PerformBulkUpdate(),()=>!Busy&&!queueRunning&&InstallableUpdatesCount>0);
        CancelWaiting=new RelayCommand(_=>{foreach(var job in Jobs.Where(j=>j.Status=="В очереди")){job.Status="Отменено";job.CancelRequested=true;}PersistJobs();RefreshRows();});
        Jobs.CollectionChanged+=(_,_)=>{foreach(var job in Jobs){job.PropertyChanged-=JobChanged;job.PropertyChanged+=JobChanged;}RefreshRows();};
        foreach(var job in Jobs)job.PropertyChanged+=JobChanged;
        RefreshRows();
    }
    void JobChanged(object? sender,PropertyChangedEventArgs e){if(e.PropertyName is nameof(Job.Progress) or nameof(Job.Status) or nameof(Job.Detail)){Changed(nameof(QueueProgress));foreach(var row in rows.Where(r=>ReferenceEquals(r.Operation,sender)))row.RefreshOperation();if(e.PropertyName==nameof(Job.Status)){Changed(nameof(InstallableUpdatesCount));CommandManager.InvalidateRequerySuggested();}}}
    public void SortRows(string column){SortDescending=SortColumn==column?!SortDescending:false;SortColumn=column;db.Write("sort-column",column);db.Write("sort-descending",SortDescending);Changed(nameof(SortField));Changed(nameof(SortDirectionText));RefreshRows();}
    public void RefreshRows(){if(metadata==null)return;IndexApplications();installedRows=installed.Select(MakeRow).ToList();IEnumerable<ApplicationRecord> source=Page switch{"IPA-файлы"=>Local,"Библиотека Apple ID"=>purchases,"Поиск в App Store"=>catalog,_=>installed};
        var filter=new AppFilters(InstallationFilter,AvailabilityFilter,CompatibilityFilter,UpdateFilter,LocalFilter,AccountFilter,Query);
        rows=(ReferenceEquals(source,installed)?installedRows:source.Select(MakeRow)).Where(r=>(!IsUpdates||r.HasUpdate)&&filter.Matches(r)).ToList();
        rows.Sort((a,b)=>CompareRows(a,b,SortColumn,SortDescending));
        foreach(var n in new[]{nameof(ApplicationRows),nameof(QueueProgress),nameof(UpdatesCount),nameof(InstallableUpdatesCount),nameof(LastMetadataCheck),nameof(MetadataStatus),nameof(UpdatesEmptyText),nameof(IsUpdates),nameof(IsInstalled),nameof(IsLocal),nameof(DeviceUsed),nameof(StoragePercent),nameof(DevicesSummary),nameof(AccountFilters),nameof(CheckRegion)})Changed(n);
        CommandManager.InvalidateRequerySuggested();
    }
    IEnumerable<AppRow> AllRows()=>installedRows;
    AppRow MakeRow(ApplicationRecord source){
        var info=metadata.Cached(source,Region);var identity=source.BundleId.Length>0?source.BundleId:info?.BundleId??"";
        var onDevice=deviceScanned?(installedByBundle.GetValueOrDefault(identity)??installedByStore.GetValueOrDefault(source.StoreId)):null;
        var local=localByIdentity.GetValueOrDefault(identity.Length>0?"bundle:"+identity:"id:"+source.StoreId);
        if(source.Path.Length>0&&File.Exists(source.Path))local=source;
        var job=Jobs.LastOrDefault(j=>identity.Length>0?j.App.BundleId==identity:j.App.StoreId==source.StoreId&&source.StoreId.Length>0);
        return new(){Source=source,Metadata=info,Installed=onDevice,Local=local,Device=ActiveDevice,DeviceScanned=deviceScanned,HasAccount=ActiveAccount!=null,Checking=metadataChecking&&info==null,Operation=job};
    }
    public static int CompareRows(AppRow a,AppRow b,string column,bool descending){
        string Value(AppRow r)=>column switch{"InstalledVersion"=>r.Installed?.Version??"","AvailableVersion"=>r.TargetVersion,"MinimumText"=>r.TargetMinimumIOS,"Availability"=>r.Availability,"Installation"=>r.Installation,"UpdateState"=>r.UpdateState,"Artist"=>r.Artist,"AccountLabel"=>r.AccountLabel,"ReleaseDate"=>r.ReleaseDate,_=>r.Name};
        var x=Value(a);var y=Value(b);bool Unknown(string value)=>value.Length==0||(column is "InstalledVersion" or "AvailableVersion" or "MinimumText")&&Versions.Compare(value,value)==null; if(column=="SizeText"&&(a.Size<=0||b.Size<=0))return a.Size==b.Size?0:a.Size<=0?1:-1; if(Unknown(x)||Unknown(y))return Unknown(x)==Unknown(y)?0:Unknown(x)?1:-1;
        int result=column=="SizeText"?a.Size.CompareTo(b.Size):column is "InstalledVersion" or "AvailableVersion" or "MinimumText"?Versions.Compare(x,y)??string.Compare(x,y,StringComparison.CurrentCultureIgnoreCase):string.Compare(x,y,StringComparison.CurrentCultureIgnoreCase);
        return descending?-result:result;
    }
    sealed class NumericStringComparer:IComparer<string>{public int Compare(string? a,string? b)=>Versions.Compare(a??"",b??"")??string.CompareOrdinal(a,b);}
    void ScheduleMetadata(){metadataCancellation?.Cancel();nextMetadataCheck=DateTime.MinValue;if(metadata!=null)_=CheckAppMetadata(false,true);}
    public async Task CheckAppMetadata(bool force,bool supersede=false){
        if(metadata==null||lifetime.IsCancellationRequested)return;
        if(metadataChecking&&!force&&!supersede)return;
        metadataCancellation?.Cancel();metadataCancellation?.Dispose();metadataCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var request=metadataCancellation;var region=Region;var deviceId=ActiveDevice?.Id;
        var apps=installed.Concat(purchases).Concat(Local).Concat(catalog).Where(a=>a.BundleId.Length>0||a.StoreId.Length>0).DistinctBy(a=>AppMetadataService.Key(a,region)).ToArray();
        if(region.Length==0||apps.Length==0){metadataChecking=false;Changed(nameof(IsMetadataChecking));metadataStatus=region.Length==0?"Укажите регион для проверки App Store.":"Нет приложений для проверки.";RefreshRows();return;}
        metadataChecking=true;metadataStatus=$"Проверяю App Store ({region.ToUpperInvariant()}): {apps.Length} приложений…";Changed(nameof(IsMetadataChecking));RefreshRows();
        try{
            var results=await Task.WhenAll(apps.Select(a=>metadata.Check(a,region,force,request.Token)));
            request.Token.ThrowIfCancellationRequested();if(region!=Region||deviceId!=ActiveDevice?.Id)return;
            metadata.Save();lastMetadataCheck=DateTime.Now.ToString("dd.MM HH:mm");metadataStatus=$"Проверено: {results.Length}. Ошибок: {results.Count(x=>x.Availability==StoreAvailability.Failed)}. Регион: {region.ToUpperInvariant()}.";nextMetadataCheck=DateTime.UtcNow.AddMinutes(30);
        }catch(OperationCanceledException){}finally{if(ReferenceEquals(request,metadataCancellation)){metadataChecking=false;Changed(nameof(IsMetadataChecking));RefreshRows();}}
    }
    public async Task TickManagement(){if(PeriodicChecks&&ActiveDevice!=null&&!Busy&&!queueRunning&&!metadataChecking&&DateTime.UtcNow>=nextMetadataCheck)await CheckAppMetadata(false);}
    async Task PerformRowAction(AppRow row){
        if(!row.UseLocal&&!row.HasAccount){Page="Настройки";Notice="Войдите в Apple ID для получения IPA.";return;}
        if(!row.CanAct||Busy){Notice=row.ActionText;NoticeKind="Предупреждение";return;}
        if(row.Installed!=null&&!row.HasUpdate&&!await Confirm("Переустановить «"+row.Name+"»? Возможна потеря локальных данных. Удаление приложения перед установкой не выполняется."))return;
        EnqueueRow(row);await Task.CompletedTask;
    }
    void EnqueueRow(AppRow row){
        if(!row.CanAct||ActiveDevice==null)return;
        if(row.Installed!=null&&Versions.Compare(row.TargetVersion,row.Installed.Version) is <0){Notice="Понижение версии под видом обновления запрещено.";return;}
        if(Jobs.Any(j=>(j.Status is "В очереди" or "Выполняется")&&j.DeviceId==ActiveDevice.Id&&(row.BundleId.Length>0?j.App.BundleId==row.BundleId:row.StoreId.Length>0&&j.App.StoreId==row.StoreId)))return;
        var app=row.UseLocal?row.Local!:new ApplicationRecord{StoreId=row.StoreId,BundleId=row.BundleId,Name=row.Name,Version=row.AvailableVersion,MinimumIOS=row.TargetMinimumIOS,Icon=row.Icon,Size=row.Size};
        Jobs.Add(new(){Kind="Установка",App=app,DeviceId=ActiveDevice.Id,AccountId=row.UseLocal?app.AccountId:ActiveAccount!.Id});PersistJobs();_=ProcessQueue();RefreshRows();
    }
    async Task PerformBulkUpdate(){var targets=AllRows().Where(r=>r.CanBulkUpdate).ToArray();if(targets.Length==0)return;if(!await Confirm($"Добавить в очередь обновления: {targets.Length}? Приложения будут обновляться последовательно без предварительного удаления."))return;foreach(var row in targets)EnqueueRow(row);Notice=$"Добавлено обновлений: {targets.Length}.";}
    public Task ImportDropped(string[] paths)=>Run(()=>ImportPaths(paths));
    async Task ImportPaths(string[] paths){int added=0,duplicates=0;var errors=new List<string>();foreach(var path in paths){if(!System.IO.Path.GetExtension(path).Equals(".ipa",StringComparison.OrdinalIgnoreCase)){errors.Add("Поддерживаются только файлы IPA.");continue;}try{var app=await Task.Run(()=>IpaPackages.Import(path,Folder));if(Local.Any(a=>a.Path==app.Path)){duplicates++;continue;}Local.Add(app);added++;}catch(Exception e){errors.Add(SafeLog.Describe(e));}}await store.FillIcons(Local.ToList(),Region,lifetime.Token);db.Write("local",Local.ToList());Page="IPA-файлы";DataChanged();Notice=$"Добавлено: {added}; дубликатов: {duplicates}; ошибок: {errors.Count}. "+string.Join(" ",errors.Distinct());_=CheckAppMetadata(false);}
}

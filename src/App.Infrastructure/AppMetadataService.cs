using App.Core;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace App.Infrastructure;

// One cache and request coordinator shared by every page. Only public identifiers go to Apple.
public sealed class AppMetadataService
{
    readonly HttpClient http;
    readonly string cacheFile;
    readonly SemaphoreSlim parallel=new(2,2);
    readonly ConcurrentDictionary<string,AppMetadata> cache=new();
    readonly ConcurrentDictionary<string,Lazy<Task<AppMetadata>>> inFlight=new();
    readonly object persistence=new();
    public AppMetadataService(string root,HttpClient? client=null) {
        http=client??new HttpClient{Timeout=TimeSpan.FromSeconds(25)};cacheFile=Path.Combine(root,"app-metadata-v1.json");
        try {if(File.Exists(cacheFile)) foreach(var pair in JsonSerializer.Deserialize<Dictionary<string,AppMetadata>>(File.ReadAllText(cacheFile))??[])cache[pair.Key]=pair.Value;}catch(Exception e)when(e is IOException or JsonException){}
    }
    public static string Key(ApplicationRecord app,string region)=>region.ToLowerInvariant()+"|"+(app.BundleId.Length>0?"bundle:"+app.BundleId:"id:"+app.StoreId);
    public void Remember(AppMetadata info) { if(info.Availability!=StoreAvailability.Available)return; if(info.BundleId.Length>0)cache[info.Region.ToLowerInvariant()+"|bundle:"+info.BundleId]=info; if(info.StoreId.Length>0)cache[info.Region.ToLowerInvariant()+"|id:"+info.StoreId]=info; }
    public AppMetadata? Cached(ApplicationRecord app,string region)=>cache.GetValueOrDefault(Key(app,region));
    public async Task<AppMetadata> Check(ApplicationRecord app,string region,bool force,CancellationToken ct) {
        if(!Regex.IsMatch(region,@"\A[a-zA-Z]{2}\z")||app.BundleId.Length==0&&!Regex.IsMatch(app.StoreId,@"\A[0-9]+\z"))return Result(app,region,StoreAvailability.Unknown);
        var key=Key(app,region);var prior=cache.GetValueOrDefault(key);
        var ttl=prior?.Availability==StoreAvailability.Failed?TimeSpan.FromSeconds(30):TimeSpan.FromMinutes(30);
        if(!force&&prior!=null&&DateTimeOffset.UtcNow-prior.CheckedAt<ttl)return prior;
        var operation=inFlight.GetOrAdd(key,_=>new(()=>Fetch(app,region,ct)));
        try{return await operation.Value.WaitAsync(ct);}catch(OperationCanceledException)when(!ct.IsCancellationRequested){inFlight.TryRemove(new KeyValuePair<string,Lazy<Task<AppMetadata>>>(key,operation));return await Check(app,region,force,ct);}finally {if(operation.IsValueCreated&&operation.Value.IsCompleted)inFlight.TryRemove(new KeyValuePair<string,Lazy<Task<AppMetadata>>>(key,operation));}
    }
    async Task<AppMetadata> Fetch(ApplicationRecord app,string region,CancellationToken ct) {
        var key=Key(app,region);await parallel.WaitAsync(ct);
        try {
            var parameter=app.BundleId.Length>0?"bundleId="+Uri.EscapeDataString(app.BundleId):"id="+app.StoreId;
            for(int attempt=0;attempt<3;attempt++) {
                using var response=await http.GetAsync("https://itunes.apple.com/lookup?entity=software&country="+region.ToLowerInvariant()+"&"+parameter,ct);
                if(response.StatusCode==HttpStatusCode.TooManyRequests||(int)response.StatusCode>=500) {
                    if(attempt==2)break;
                    var delay=response.Headers.RetryAfter?.Delta??TimeSpan.FromMilliseconds(500*Math.Pow(2,attempt));
                    if(delay>TimeSpan.FromSeconds(15))break;await Task.Delay(delay,ct);continue;
                }
                response.EnsureSuccessStatusCode();if(response.Content.Headers.ContentLength>4*1024*1024)throw new InvalidDataException();
                await response.Content.LoadIntoBufferAsync(4*1024*1024,ct);
                using var body=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if(!body.RootElement.TryGetProperty("results",out var results)||results.ValueKind!=JsonValueKind.Array)throw new JsonException();
                foreach(var item in results.EnumerateArray()) {
                    string V(string name)=>item.TryGetProperty(name,out var v)?v.ToString():"";
                    if(app.BundleId.Length>0?V("bundleId")!=app.BundleId:V("trackId")!=app.StoreId)continue;
                    long.TryParse(V("fileSizeBytes"),out var size);
                    var result=new AppMetadata(V("trackId"),V("bundleId"),V("trackName"),V("version"),V("minimumOsVersion"),V("artistName"),V("artworkUrl100"),size,V("currentVersionReleaseDate"),V("releaseNotes"),region.ToLowerInvariant(),StoreAvailability.Available,DateTimeOffset.UtcNow);
                    Remember(result);return result;
                }
                var knownElsewhere=cache.Values.Any(x=>x.Region!=region.ToLowerInvariant()&&x.Availability==StoreAvailability.Available&&(app.BundleId.Length>0?x.BundleId==app.BundleId:x.StoreId==app.StoreId));
                var missing=Result(app,region,knownElsewhere?StoreAvailability.RegionUnavailable:StoreAvailability.NotFound);cache[key]=missing;return missing;
            }
        }catch(Exception e)when(e is HttpRequestException or JsonException or InvalidDataException || e is OperationCanceledException&&!ct.IsCancellationRequested){}
        finally {parallel.Release();}
        var prior=cache.GetValueOrDefault(key);var failed=prior is {Version.Length: >0}?prior with {Availability=StoreAvailability.Failed,CheckedAt=DateTimeOffset.UtcNow}:Result(app,region,StoreAvailability.Failed);cache[key]=failed;return failed;
    }
    static AppMetadata Result(ApplicationRecord app,string region,StoreAvailability status)=>new(app.StoreId,app.BundleId,"","","","","",0,"","",region,status,DateTimeOffset.UtcNow);
    public void Save() {lock(persistence){try{Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);var temp=cacheFile+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(cache));File.Move(temp,cacheFile,true);}catch(IOException){}}}
}

using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace App.Updates;
public sealed record AvailableUpdate(ReleaseManifest Manifest,string Notes,Uri Archive,byte[] ManifestBytes,byte[] Signature);
public sealed record UpdateCheck(string Message,AvailableUpdate? Update=null);
public sealed record PreparedUpdate(string Directory,string Target,string Version);
public sealed class UpdateClient(HttpClient? client=null,string? publicKey=null)
{
    readonly HttpClient http=client??new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromMinutes(10)};
    readonly string trustedKey=publicKey??ReleaseTrust.PublicKey;
    public static bool IsReleaseAsset(Uri uri)=>uri.Scheme=="https"&&uri.IsDefaultPort&&uri.UserInfo.Length==0&&uri.Host=="github.com"&&uri.AbsolutePath.StartsWith($"/{ReleaseManifest.Repository}/releases/download/",StringComparison.Ordinal);
    static bool IsDownloadHost(Uri uri)=>IsReleaseAsset(uri)||uri.Scheme=="https"&&uri.IsDefaultPort&&uri.UserInfo.Length==0&&uri.Host=="release-assets.githubusercontent.com";
    async Task<HttpResponseMessage> Get(Uri uri,CancellationToken ct,bool api=false) {
        for(var i=0;i<5;i++) {
            if(!(api&&uri.Host=="api.github.com")&&!IsDownloadHost(uri))throw new InvalidDataException("Недоверенный адрес обновления.");
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);request.Headers.UserAgent.ParseAdd("BredStudio-iPhoneAppManager/"+ProductVersion.Current);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(api?"application/vnd.github+json":"application/octet-stream"));
            var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if((int)response.StatusCode is >=300 and <400) {var location=response.Headers.Location;response.Dispose();if(location==null)throw new HttpRequestException("Нет адреса перенаправления.");uri=new(uri,location);api=false;continue;}
            return response;
        }
        throw new HttpRequestException("Слишком много перенаправлений.");
    }
    async Task<byte[]> Small(Uri uri,int limit,CancellationToken ct) {using var response=await Get(uri,ct);response.EnsureSuccessStatusCode();await using var src=await response.Content.ReadAsStreamAsync(ct);using var dst=new MemoryStream();var b=new byte[4096];int n;while((n=await src.ReadAsync(b,ct))>0){if(dst.Length+n>limit)throw new InvalidDataException("Ответ обновления слишком велик.");dst.Write(b,0,n);}return dst.ToArray();}
    public async Task<UpdateCheck> Check(CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try {
            using var response=await Get(new($"https://api.github.com/repos/{ReleaseManifest.Repository}/releases/latest"),timeout.Token,true);
            if(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)return new("Обновления недоступны: репозиторий закрыт, релиз не опубликован или GitHub ограничил запросы.");
            response.EnsureSuccessStatusCode();if(response.Content.Headers.ContentLength>1024*1024)throw new InvalidDataException("Ответ GitHub слишком велик.");
            using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));var root=json.RootElement;
            var tag=root.GetProperty("tag_name").GetString()??"";if(!tag.StartsWith('v'))throw new InvalidDataException("Неверный тег релиза.");
            var version=ProductVersion.Parse(tag[1..]);if(version<=ProductVersion.Parse(ProductVersion.Current))return new("Установлена актуальная версия "+ProductVersion.Current+".");
            var assets=root.GetProperty("assets").EnumerateArray().ToDictionary(x=>x.GetProperty("name").GetString()!,x=>new Uri(x.GetProperty("browser_download_url").GetString()!));
            if(!assets.TryGetValue("update.json",out var manifestUrl)||!assets.TryGetValue("update.json.sig",out var sigUrl)||!IsReleaseAsset(manifestUrl)||!IsReleaseAsset(sigUrl))throw new InvalidDataException("В релизе отсутствует подписанный манифест.");
            var raw=await Small(manifestUrl,16384,timeout.Token);var sig=await Small(sigUrl,512,timeout.Token);var manifest=ReleaseTrust.Verify(raw,sig,trustedKey);
            if(manifest.Version!=tag[1..]||!assets.TryGetValue(manifest.Asset,out var archive)||!IsReleaseAsset(archive)||!archive.AbsolutePath.Contains("/"+tag+"/",StringComparison.Ordinal))throw new InvalidDataException("Файл обновления не соответствует версии релиза.");
            var notes=root.TryGetProperty("body",out var body)?body.GetString()??"":"";if(notes.Length>16000)notes=notes[..16000];
            return new("Доступна версия "+manifest.Version+".",new(manifest,notes,archive,raw,sig));
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){return new("GitHub не ответил вовремя. Повторите проверку позже.");}
        catch(Exception e) when(e is HttpRequestException or JsonException or InvalidDataException or System.Security.Cryptography.CryptographicException or FormatException or ArgumentException or KeyNotFoundException){return new("Обновления не проверены: "+(e is System.Security.Cryptography.CryptographicException?"неверная подпись релиза.":"GitHub недоступен или релиз не прошёл проверку."));}
    }
    public async Task<PreparedUpdate> Download(AvailableUpdate update,string dataRoot,string target,IProgress<double> progress,CancellationToken ct) {
        var directory=Path.Combine(dataRoot,"updates",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        try {
            var zip=Path.Combine(directory,"payload.zip");using var response=await Get(update.Archive,ct);response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength is long n&&n!=update.Manifest.Size)throw new InvalidDataException("Размер файла обновления не совпал.");
            await using(var src=await response.Content.ReadAsStreamAsync(ct))await using(var dst=File.Create(zip)) {
                var b=new byte[65536];int read;long total=0;while((read=await src.ReadAsync(b,ct))>0){total+=read;if(total>update.Manifest.Size)throw new InvalidDataException("Файл обновления превышает подписанный размер.");await dst.WriteAsync(b.AsMemory(0,read),ct);progress.Report(total*100d/update.Manifest.Size);}
            }
            await ReleaseTrust.VerifyArchive(zip,update.Manifest,ct);
            await File.WriteAllBytesAsync(Path.Combine(directory,"update.json"),update.ManifestBytes,ct);await File.WriteAllBytesAsync(Path.Combine(directory,"update.json.sig"),update.Signature,ct);
            File.Copy(Path.Combine(AppContext.BaseDirectory,ReleaseManifest.Updater),Path.Combine(directory,ReleaseManifest.Updater));
            return new(directory,Path.GetFullPath(target),update.Manifest.Version);
        }catch {Directory.Delete(directory,true);throw;}
    }
}

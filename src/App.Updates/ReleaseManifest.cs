using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace App.Updates;

public sealed record ReleaseVersion(Version Numeric, int? Candidate) : IComparable<ReleaseVersion>
{
    public int CompareTo(ReleaseVersion? other) { if(other==null)return 1;var n=Numeric.CompareTo(other.Numeric);if(n!=0)return n;return Candidate==other.Candidate?0:Candidate==null?1:other.Candidate==null?-1:Candidate.Value.CompareTo(other.Candidate.Value); }
    public static bool operator <=(ReleaseVersion a,ReleaseVersion b)=>a.CompareTo(b)<=0;
    public static bool operator >=(ReleaseVersion a,ReleaseVersion b)=>a.CompareTo(b)>=0;
    public static bool operator <(ReleaseVersion a,ReleaseVersion b)=>a.CompareTo(b)<0;
    public static bool operator >(ReleaseVersion a,ReleaseVersion b)=>a.CompareTo(b)>0;
}
public static class ProductVersion
{
    public static string Current => System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(ProductVersion).Assembly)?.InformationalVersion ?? typeof(ProductVersion).Assembly.GetName().Version!.ToString(3);
    public static ReleaseVersion Parse(string value) {
        var match=Regex.Match(value,@"\A(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-rc\.([1-9]\d*))?\z");
        if(!match.Success)throw new InvalidDataException("Некорректная версия обновления.");
        var parts=value.Split('-');if(!Version.TryParse(parts[0],out var numeric))throw new InvalidDataException("Некорректная версия обновления.");int? candidate=null;if(match.Groups[4].Success){if(!int.TryParse(match.Groups[4].Value,out var number))throw new InvalidDataException("Некорректная RC-версия.");candidate=number;}return new(numeric,candidate);
    }
}
public sealed record ReleaseManifest(int Format,string Version,string Asset,string Sha256,long Size)
{
    public const string Repository="BredStudioOfficial/iPhoneAppManager";
    public const string Executable="iPhoneAppManager.exe";
    public const string Updater="iPhoneAppManager.Updater.exe";
    public void Validate() {
        ProductVersion.Parse(Version);
        if(Format!=1||Asset!=$"iPhoneAppManager_{Version}_Windows_x64.zip"||!Regex.IsMatch(Sha256,@"\A[0-9a-fA-F]{64}\z")||Size<=0||Size>1024L*1024*1024)throw new InvalidDataException("Некорректный манифест обновления.");
    }
}
public static class ReleaseTrust
{
    public static string PublicKey { get {using var stream=typeof(ReleaseTrust).Assembly.GetManifestResourceStream("BredStudio.UpdatePublicKey")!;using var reader=new StreamReader(stream);return reader.ReadToEnd();} }
    public static ReleaseManifest Verify(byte[] manifest,byte[] signature,string? publicKey=null) {
        if(manifest.Length>16384||signature.Length>512)throw new InvalidDataException("Слишком большой манифест обновления.");
        using var key=ECDsa.Create();key.ImportFromPem(publicKey??PublicKey);
        if(!key.VerifyData(manifest,signature,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence))throw new CryptographicException("Подпись Bred Studio не прошла проверку. Обновление не установлено.");
        var result=JsonSerializer.Deserialize<ReleaseManifest>(manifest)??throw new InvalidDataException("Манифест пуст.");result.Validate();return result;
    }
    public static async Task VerifyArchive(string path,ReleaseManifest manifest,CancellationToken ct) {
        if(new FileInfo(path).Length!=manifest.Size)throw new InvalidDataException("Размер обновления не совпал.");
        await using var stream=File.OpenRead(path);var digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));
        if(!digest.Equals(manifest.Sha256,StringComparison.OrdinalIgnoreCase))throw new CryptographicException("SHA-256 обновления не совпал.");
    }
    public static void Extract(string archive,string destination) {
        var root=Path.GetFullPath(destination)+Path.DirectorySeparatorChar;Directory.CreateDirectory(destination);
        using var zip=ZipFile.OpenRead(archive);if(zip.Entries.Count>5000)throw new InvalidDataException("Слишком много файлов обновления.");
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0;
        foreach(var entry in zip.Entries) {
            var name=entry.FullName.Replace('\\','/');
            if(name.StartsWith('/')||name.Contains(':')||name.Split('/').Any(s=>s==".."||s.EndsWith(' ')||s.EndsWith('.'))||((entry.ExternalAttributes>>16)&0xf000)==0xa000)throw new InvalidDataException("Небезопасный путь в обновлении.");
            var path=Path.GetFullPath(Path.Combine(destination,name));if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase)||!paths.Add(path))throw new InvalidDataException("Повторяющийся или небезопасный путь.");
            total=checked(total+entry.Length);if(total>2L*1024*1024*1024||entry.Length>1024L*1024*1024)throw new InvalidDataException("Распакованное обновление слишком велико.");
            if(name.EndsWith('/')){Directory.CreateDirectory(path);continue;}
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);entry.ExtractToFile(path,false);
        }
        if(!File.Exists(Path.Combine(destination,ReleaseManifest.Executable))||!File.Exists(Path.Combine(destination,ReleaseManifest.Updater)))throw new InvalidDataException("В обновлении нет основного EXE или обновляющего компонента.");
    }
}

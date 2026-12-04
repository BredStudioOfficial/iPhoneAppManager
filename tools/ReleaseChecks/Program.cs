using App.Core;
using App.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;
using System.IO.Compression;
var mode=args[0];var root=Path.GetFullPath(args[1]);
if(!root.StartsWith(Path.Combine(Directory.GetCurrentDirectory(),".tools")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new Exception("Isolated workspace .tools profile required");
Directory.CreateDirectory(root);
string Hash(string p)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));
Dictionary<string,JsonElement> State(){using var c=new SqliteConnection($"Data Source={Path.Combine(root,"library.db")};Pooling=False");c.Open();using var query=c.CreateCommand();query.CommandText="SELECT key,value FROM state";using var r=query.ExecuteReader();var result=new Dictionary<string,JsonElement>();while(r.Read())result[r.GetString(0)]=JsonSerializer.Deserialize<JsonElement>(r.GetString(1));return result;}
var baseline=Path.Combine(root,"release-check-baseline.json");
if(mode=="seed"){
 var cache=Path.Combine(root,"cache");Directory.CreateDirectory(cache);var ipa=Path.Combine(cache,"preserved.ipa");using(var zip=ZipFile.Open(ipa,ZipArchiveMode.Create)){var e=zip.CreateEntry("Payload/Preserved.app/Info.plist");using var w=new StreamWriter(e.Open());w.Write("<plist><dict><key>CFBundleIdentifier</key><string>com.example.preservation</string><key>CFBundleShortVersionString</key><string>1.0</string></dict></plist>");}
 var package=IpaPackages.Inspect(ipa);package.BundleId="";package.AccountId="A";package.AccountLabel="Demo A";
 using(var db=new Repository(root)){db.Write("accounts",new[]{new Account("A","Demo A","us"),new Account("B","Demo B","us")});db.Write("active-account","A");db.Write("folder",cache);db.Write("theme-mode","Тёмная");db.Write("periodic-checks",false);db.Write("purchases-source-A",2);db.Write("purchases-A",new[]{new ApplicationRecord{Name="Preserved history",AccountId="A",Status="Устройство не просканировано"}});db.Write("local",new[]{package});db.Write("jobs",new[]{new Job{Kind="Р—Р°РіСЂСѓР·РєР°",App=package,AccountId="A",Status="Р—Р°РІРµСЂС€РµРЅРѕ",Progress=100}});}
 var sessions=Path.Combine(root,"accounts","A");Directory.CreateDirectory(sessions);File.WriteAllText(Path.Combine(sessions,"cookies"),"synthetic-session-preservation-fixture");new SecretStore().Seal(sessions);
 File.WriteAllText(baseline,JsonSerializer.Serialize(new{State=State(),IpaHash=Hash(ipa),SessionHash=Hash(Path.Combine(sessions,"cookies.dpapi"))}));Console.WriteLine("Synthetic database, settings, history, completed queue, cache and DPAPI session seeded");
}else if(mode=="check"){
 using var original=JsonDocument.Parse(File.ReadAllText(baseline));var expected=original.RootElement.GetProperty("State");var actual=State();
 foreach(var key in new[]{"accounts","active-account","folder","theme-mode","periodic-checks","purchases-source-A","purchases-A","local"})if(!JsonElement.DeepEquals(expected.GetProperty(key),actual[key]))throw new Exception("State changed: "+key);
 var oldJob=expected.GetProperty("jobs")[0];var newJob=actual["jobs"][0];foreach(var key in new[]{"Kind","AccountId","Status","Progress","DeviceId"})if(!JsonElement.DeepEquals(oldJob.GetProperty(key),newJob.GetProperty(key)))throw new Exception("Queue changed: "+key);
 var ipa=Path.Combine(root,"cache","preserved.ipa");var session=Path.Combine(root,"accounts","A","cookies.dpapi");if(Hash(ipa)!=original.RootElement.GetProperty("IpaHash").GetString()||Hash(session)!=original.RootElement.GetProperty("SessionHash").GetString())throw new Exception("Cached package or protected session changed");
 Console.WriteLine(JsonSerializer.Serialize(new{Accounts=true,Settings=true,PurchaseHistory=true,Queue=true,CachedIpaSha256=true,DpapiSessionSha256=true}));
}else throw new Exception("Use seed/check");

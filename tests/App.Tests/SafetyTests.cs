using System.IO.Compression;
using System.Text;
using App.Core;
using App.Infrastructure;
using Xunit;

namespace App.Tests;

public sealed class SafetyTests : IDisposable
{
    readonly string temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "iPhoneAppManager-tests-" + Guid.NewGuid().ToString("N"));
    public SafetyTests() => Directory.CreateDirectory(temp);
    public void Dispose() => Directory.Delete(temp, true);
    [Theory]
    [InlineData("1.10", "1.9", 1)]
    [InlineData("1.0.0", "1", 0)]
    [InlineData("17.0", "18.0", -1)]
    [InlineData("99999999999999999999999999", "2", 1)]
    public void CompareNumericVersions(string a, string b, int expected) => Assert.Equal(expected, Versions.Compare(a, b));
    [Theory]
    [InlineData("1.beta")]
    [InlineData("")]
    [InlineData("1..0")]
    public void UnknownVersionIsNotAnUpdate(string version) => Assert.Null(Versions.Compare(version, "1"));
    [Theory]
    [InlineData("../outside.exe")]
    [InlineData("/absolute")]
    [InlineData("C:/escape")]
    [InlineData("safe/../../escape")]
    [InlineData("safe\\..\\escape")]
    public void RejectArchiveTraversal(string path) => Assert.Throws<ManagerException>(() => ArchiveSafety.ValidatePath(path));
    [Fact] public void AcceptRelativePath() => ArchiveSafety.ValidatePath("Payload/Example.app/Info.plist");
    [Fact] public void UnknownBundleCannotBeCalledMissing() { var p = new List<ApplicationRecord> { new() { StoreId = "123", Name = "Removed" } }; Versions.Match(p, Array.Empty<ApplicationRecord>()); Assert.Equal("Не сопоставлено", p[0].Status); }
    [Fact] public void NoDeviceScanCannotBeCalledMissing() { var p = new List<ApplicationRecord> { new() { BundleId = "com.test" } }; Versions.Match(p, null); Assert.Equal("Устройство не просканировано", p[0].Status); }
    [Fact] public void MatchShowsActualInstalledVersion() { var p = new List<ApplicationRecord> { new() { BundleId = "com.test", Version = "2.0" } }; Versions.Match(p, new[] { new ApplicationRecord { BundleId = "com.test", Version = "1.7" } }); Assert.Equal("1.7", p[0].InstalledVersion); Assert.Equal("Доступно обновление", p[0].Status); }
    string MakeIpa(string? extra = null, string? body = null) { var path = System.IO.Path.Combine(temp, Guid.NewGuid() + ".ipa"); using var zip = ZipFile.Open(path, ZipArchiveMode.Create); var e = zip.CreateEntry("Payload/Test.app/Info.plist"); using (var w = new StreamWriter(e.Open())) w.Write(body ?? "<plist version=\"1.0\"><dict><key>CFBundleIdentifier</key><string>com.example.test</string><key>CFBundleShortVersionString</key><string>1.0</string><key>CFBundleDisplayName</key><string>Тест</string><key>MinimumOSVersion</key><string>17.0</string></dict></plist>"); if (extra != null) zip.CreateEntry(extra); return path; }
    [Fact] public void InspectRealZipMetadata() { var app = IpaPackages.Inspect(MakeIpa()); Assert.Equal("com.example.test", app.BundleId); Assert.Equal("Тест", app.Name); Assert.Equal("17.0", app.MinimumIOS); }
    [Fact] public void RejectTraversalInsideIpa() => Assert.Throws<ManagerException>(() => IpaPackages.Inspect(MakeIpa("../outside")));
    [Fact] public void RejectMissingMetadata() => Assert.Throws<ManagerException>(() => IpaPackages.Inspect(MakeIpa(body: "<plist><dict/></plist>")));
    [Fact] public void RejectDamagedArchive() { var p = System.IO.Path.Combine(temp, "bad.ipa"); File.WriteAllText(p, "bad zip"); Assert.Throws<ManagerException>(() => IpaPackages.Inspect(p)); }
    [Fact] public void DownloadedPackageCacheIsContentAddressedAndIdempotent() { var p = MakeIpa(); var dest = System.IO.Path.Combine(temp, "library"); var a = IpaPackages.Import(p, dest); var b = IpaPackages.Import(p, dest); Assert.Equal(a.Path, b.Path); Assert.Single(Directory.GetFiles(dest)); Assert.True(File.Exists(p)); }
    [Fact] public void ParseInstalledXmlAndRejectUnknownOutput() { var a = DeviceService.ParseApps("noise\n<plist><array><dict><key>CFBundleIdentifier</key><string>a.b</string><key>CFBundleShortVersionString</key><string>1.9</string></dict></array></plist>\n"); Assert.Single(a); Assert.Equal("1.9", a[0].Version); Assert.Throws<ManagerException>(() => DeviceService.ParseApps("not a list")); }
    [Fact] public void SqlitePersistsQueueAndAccountIsolation() { var path = System.IO.Path.Combine(temp, "data"); using (var db = new Repository(path)) { db.Write("jobs", new[] { new Job { Status = "Выполняется", AccountId = "B", DeviceId = "device" } }); db.Write("purchases-A", new[] { new ApplicationRecord { Name = "A" } }); db.Write("purchases-B", new[] { new ApplicationRecord { Name = "B" } }); } using (var db = new Repository(path)) { Assert.Equal("B", db.Read("jobs", new List<Job>())[0].AccountId); Assert.Equal("A", db.Read("purchases-A", new List<ApplicationRecord>())[0].Name); Assert.Equal("B", db.Read("purchases-B", new List<ApplicationRecord>())[0].Name); } }
    [Fact] public void DpapiProtectsAndRestoresSession() { var dir = System.IO.Path.Combine(temp, "account"); Directory.CreateDirectory(dir); var f = System.IO.Path.Combine(dir, "cookies"); File.WriteAllText(f, "secret-test-value"); var vault = new SecretStore(); vault.Seal(dir); Assert.False(File.Exists(f)); Assert.DoesNotContain("secret-test-value", Encoding.UTF8.GetString(File.ReadAllBytes(f + ".dpapi"))); vault.Unseal(dir); Assert.Equal("secret-test-value", File.ReadAllText(f)); vault.Seal(dir); Assert.False(File.Exists(f)); }
    [Fact] public void NativeJsonParsesFinalObject() { var j = StoreService.ParseJson("noise\n{\"success\":true,\"apps\":[]}\n"); Assert.True(j.GetProperty("success").GetBoolean()); }
    [Fact] public void RawTokensAreNotExposed() { const string token = "token-private-123"; Assert.DoesNotContain(token, SafeLog.ToolError("error " + token)); Assert.DoesNotContain(token, SafeLog.Describe(new IOException(token))); }
    [Fact] public async Task ProcessCancellationStopsChild() { using var cts = new CancellationTokenSource(300); var runner = new ProcessRunner(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.Run(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", "ping -n 20 127.0.0.1 >nul"], cts.Token)); }
    [Fact] public async Task HiddenTtyTransmitsInputWithoutArgumentsOrTranscript() { int calls = 0; var r = await ConsoleLogin.Run(System.IO.Path.Combine(AppContext.BaseDirectory, "probe", "ConsoleProbe.exe"), [], temp, _ => { calls++; return Task.FromResult<string?>("test-value"); }, new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token); Assert.Equal(0, r.Code); Assert.Equal(2, calls); Assert.True(StoreService.ParseJson(r.Output).GetProperty("success").GetBoolean()); Assert.DoesNotContain("test-value", r.Output); Assert.DoesNotContain("private@example.invalid", r.Output); }
    [Fact] public void RecoveryDoesNotRepeatInstallAutomatically() { var jobs = new[] { new Job { Status = "Выполняется", Kind = "Установка" }, new Job { Status = "Завершено" }, new Job { Status = "В очереди" } }; QueueRecovery.Restore(jobs); Assert.Equal("Прервано", jobs[0].Status); Assert.Equal("Завершено", jobs[1].Status); Assert.Equal("Прервано", jobs[2].Status); }
    [Fact] public async Task LoginCancellationStopsHelperBeforePassword() { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConsoleLogin.Run(System.IO.Path.Combine(AppContext.BaseDirectory, "probe", "ConsoleProbe.exe"), [], temp, _ => Task.FromResult<string?>(null), cts.Token)); }
    [Fact] public void RejectOverflowBinaryPlistTrailer() { var bytes = new byte[40]; Encoding.ASCII.GetBytes("bplist00").CopyTo(bytes, 0); bytes[14] = 8; bytes[15] = 8; for (int i = 16; i < 24; i++) bytes[i] = 255; Assert.Throws<FormatException>(() => IPADredd.PlistReader.Parse(bytes)); }
}



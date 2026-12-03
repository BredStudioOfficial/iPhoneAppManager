using System.Net;
using System.Net.Http;
using System.Text;
using App.Core;
using App.Infrastructure;
using Xunit;

namespace App.Tests;

public sealed class AccountsAndIconsTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "iphone-icons-test-" + Guid.NewGuid().ToString("N"));
    static readonly byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
    public AccountsAndIconsTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    [Theory]
    [InlineData("<plist><string>owner@example.com</string></plist>", "owner@example.com")]
    [InlineData("<plist><string> owner@example.com </string></plist>", "owner@example.com")]
    [InlineData("<plist><string>o***@example.com</string></plist>", "")]
    [InlineData("<plist><dict><key>AppleID</key><string>other@example.com</string></dict></plist>", "")]
    [InlineData("<plist><integer>1234567890</integer></plist>", "")]
    [InlineData("ERROR: InvalidDomain", "")]
    public void ParseOnlyActualUnmaskedAccountString(string input, string expected) => Assert.Equal(expected, DeviceAccounts.ParseAppleId(input));
    [Fact] public void SelectSavedAccountIgnoringEmailCase() { var a = new Account("a", "Owner@Example.com"); Assert.Same(a, DeviceAccounts.Select(new("d", "n", "m", "18", 0, 0, "owner@example.com"), [a], null)); }
    [Fact] public void ExplicitAccountBLinkTakesPriority() { var a = new Account("a", "a@example.com"); var b = new Account("b", "b@example.com"); Assert.Same(b, DeviceAccounts.Select(new("d", "n", "m", "18", 0, 0, a.Label), [a, b], b.Id)); }
    [Fact] public void UnknownPhoneDoesNotChooseRandomAccount() => Assert.Null(DeviceAccounts.Select(new("d", "n", "m", "18", 0, 0), [new("a", "a@example.com")], null));
    [Fact] public void LinkedAccountWorksWhenUsbDoesNotExposeId() { var b = new Account("b", "b@example.com"); Assert.Same(b, DeviceAccounts.Select(new("d", "n", "m", "18", 0, 0), [b], b.Id)); }
    [Theory]
    [InlineData("https://is1-ssl.mzstatic.com/image.jpg", true)]
    [InlineData("https://mzstatic.com.evil.example/image.jpg", false)]
    [InlineData("http://is1-ssl.mzstatic.com/image.jpg", false)]
    [InlineData("https://is1-ssl.mzstatic.com:8443/image.jpg", false)]
    [InlineData("file:///C:/test.png", false)]
    public void ArtworkHostIsRestricted(string url, bool expected) => Assert.Equal(expected, IconCache.IsAppleArtwork(url));
    [Fact] public void StorageUsesAvailableAmountInsteadOfTotalDataAvailable() { var s = DeviceService.ParseStorage(DeviceService.ParseInfo("TotalDiskCapacity: 128000000000\nAmountDataAvailable: 5440000000\nTotalDataAvailable: 60200000000\n")); Assert.Equal(5440000000L, s.Free); Assert.Equal(128000000000L, s.Total); var d = new Device("private-id", "Телефон", "iPhone14,5", "27.3", s.Total, s.Free); Assert.Equal("iPhone 13", d.ModelName); Assert.DoesNotContain("private-id", d.ToString()); }
    [Theory]
    [InlineData("TotalDataAvailable: 60200000000", -1)]
    [InlineData("AmountDataAvailable: 0", 0)]
    [InlineData("AmountDataAvailable: invalid", -1)]
    [InlineData("AmountDataAvailable: -5", -1)]
    public void MissingOrInvalidFreeSpaceIsNotInvented(string output, long expected) => Assert.Equal(expected, DeviceService.ParseStorage(DeviceService.ParseInfo(output)).Free);
    [Fact] public void FreeSpaceCannotExceedPhysicalCapacity() => Assert.Equal(-1, DeviceService.ParseStorage(DeviceService.ParseInfo("TotalDiskCapacity: 128000000000\nAmountDataAvailable: 256000000000")).Free);
    sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Calls++; return Task.FromResult(respond(request)); }
    }
    [Fact] public async Task CacheSurvivesNetworkLossAndDoesNotSaveHtml() { var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(png) }); using var client = new HttpClient(handler); var cache = new IconCache(root, client); var app = new ApplicationRecord { BundleId = "com.test", Version = "1", Icon = "https://is1-ssl.mzstatic.com/a.png" }; var path = await cache.Get(app, CancellationToken.None); Assert.True(File.Exists(path)); Assert.Equal(png, File.ReadAllBytes(path)); app.Icon = ""; Assert.Equal(path, await cache.Get(app, CancellationToken.None)); Assert.Equal(1, handler.Calls); var badHandler = new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent("<html>no image</html>") }); using var bad = new HttpClient(badHandler); Assert.Empty(await new IconCache(root, bad).Get(new() { BundleId = "other", Icon = "https://is1-ssl.mzstatic.com/b.png" }, CancellationToken.None)); }
    [Fact] public async Task RejectRedirectToUntrustedHost() { var handler = new Handler(_ => { var response = new HttpResponseMessage(HttpStatusCode.Redirect); response.Headers.Location = new("https://example.com/image.jpg"); return response; }); using var client = new HttpClient(handler); Assert.Empty(await new IconCache(root, client).Get(new() { BundleId = "a", Icon = "https://is1-ssl.mzstatic.com/a.png" }, CancellationToken.None)); Assert.Equal(1, handler.Calls); }
    [Fact] public async Task InstalledArtworkLookupNeverOverwritesInstalledVersion() { var handler = new Handler(request => request.RequestUri!.Host == "itunes.apple.com" ? new(HttpStatusCode.OK) { Content = new StringContent("{\"results\":[{\"bundleId\":\"com.test\",\"version\":\"99.0\",\"trackName\":\"Catalog name\",\"artworkUrl100\":\"https://is1-ssl.mzstatic.com/icon.png\"}]}", Encoding.UTF8, "application/json") } : new(HttpStatusCode.OK) { Content = new ByteArrayContent(png) }); using var client = new HttpClient(handler); var store = new StoreService(new MissingTools(), new(), new SecretStore(), root, client, new IconCache(root, client)); var app = new ApplicationRecord { BundleId = "com.test", Name = "Installed name", Version = "1.2" }; Assert.Equal(1, await store.FillIcons(new[] { app }, "ru", CancellationToken.None)); Assert.Equal("1.2", app.Version); Assert.Equal("Installed name", app.Name); Assert.True(File.Exists(app.Icon)); Assert.Equal(2, handler.Calls); }
    [Fact] public async Task MissingCatalogAppDoesNotBreakInstalledList() { var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent("{\"results\":[]}") }); using var client = new HttpClient(handler); var app = new ApplicationRecord { BundleId = "com.removed", Version = "1" }; var store = new StoreService(new MissingTools(), new(), new SecretStore(), root, client, new IconCache(root, client)); Assert.Equal(0, await store.FillIcons(new[] { app }, "ru", CancellationToken.None)); Assert.Equal("1", app.Version); }
    [Fact] public async Task IpaArtworkLoadsWithoutAnyNetwork() { var path = Path.Combine(root, "test.ipa"); using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create)) { var e = zip.CreateEntry("Payload/Test.app/Info.plist"); using (var w = new StreamWriter(e.Open())) w.Write("<plist><dict/></plist>"); var icon = zip.CreateEntry("iTunesArtwork"); using var data = icon.Open(); data.Write(png); } var handler = new Handler(_ => throw new Exception("Unexpected network")); using var client = new HttpClient(handler); var iconPath = await new IconCache(root, client).Get(new() { BundleId = "com.test", Path = path }, CancellationToken.None); Assert.True(File.Exists(iconPath)); Assert.Equal(0, handler.Calls); }
    [Theory]
    [InlineData("{\"success\":true,\"storefront\":\"TR\"}", "tr")]
    [InlineData("{\"success\":true,\"storefront\":\"us\"}", "us")]
    [InlineData("{\"success\":true}", "")]
    [InlineData("{\"success\":true,\"storefront\":\"143469-16,29\"}", "")]
    [InlineData("{\"success\":true,\"storefront\":null}", "")]
    [InlineData("{\"success\":false,\"storefront\":\"RU\"}", "")]
    public void AccountCountryComesFromSuccessfulAuthInfo(string json, string expected)
    {
        var original = new Account("stable-id", "owner@example.invalid", "");
        var resolved = StoreService.ResolveAccountRegion(original, StoreService.ParseJson(json));
        Assert.Equal(expected, resolved.Region); Assert.Equal(original.Id, resolved.Id); Assert.Equal(original.Label, resolved.Label);
    }
    [Fact] public void MissingCountryPreservesSavedRegion() => Assert.Equal("tr", StoreService.ResolveAccountRegion(new("id", "owner@example.invalid", "tr"), StoreService.ParseJson("{\"success\":true}")).Region);
    [Fact] public async Task UnknownCountryDoesNotDiscardPurchaseMetadataInput()
    {
        var app = new ApplicationRecord { StoreId = "123", Name = "Purchased" };
        var service = new StoreService(new MissingTools(), new(), new SecretStore(), root);
        await service.SearchMetadata(new[] { app }, "", CancellationToken.None);
        Assert.Equal("Purchased", app.Name);
    }
    [Fact] public void PurchaseHistoryIncludesOnlyIosAppsAndDeduplicates()
    {
        var account = new Account("A", "owner@example.invalid");
        var apps = StoreService.ParsePurchaseHistory("""
            {"apps":[{"id":"1","kind":"iOS App","name":"Old name"},{"id":"1","kind":"iOS App","name":"New name"},{"id":"2","kind":"In-App Purchase","name":"Coins"},{"id":"3","kind":"Mac App","name":"Desktop"},{"id":"4","kind":"Book","name":"Book"},{"id":"bad","kind":"iOS App","name":"Bad ID"}]}
            """, account);
        var app = Assert.Single(apps); Assert.Equal("1", app.StoreId); Assert.Equal("Old name", app.Name); Assert.Equal("A", app.AccountId);
    }
    [Theory]
    [InlineData("{\"apps\":[{\"id\":\"1\",\"name\":\"Global search result\"}]}")]
    [InlineData("{\"success\":false,\"apps\":[]}")]
    [InlineData("{\"results\":[{\"trackId\":1,\"trackName\":\"Catalog\"}]}")]
    public void SearchOrFailurePayloadCannotReplaceHistory(string json) => Assert.Throws<ManagerException>(() => StoreService.ParsePurchaseHistory(json, new("A", "owner@example.invalid")));
    [Fact] public async Task MetadataCannotAppendCatalogAppsOrRenameHistory()
    {
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent("""
            {"results":[{"trackId":123,"trackName":"Renamed in catalog","bundleId":"com.purchased"},{"trackId":999,"trackName":"Never purchased","bundleId":"com.other"}]}
            """) });
        using var client = new HttpClient(handler);
        var purchased = new List<ApplicationRecord> { new() { StoreId = "123", Name = "Original purchase name" } };
        await new StoreService(new MissingTools(), new(), new SecretStore(), root, client).SearchMetadata(purchased, "us", CancellationToken.None);
        var app = Assert.Single(purchased); Assert.Equal("123", app.StoreId); Assert.Equal("Original purchase name", app.Name);
    }
    sealed class MissingTools : IToolManager { public string Find(string tool) => throw new Exception("Unexpected tool invocation"); public string Diagnose() => ""; public Task Setup(IProgress<double> progress, CancellationToken ct) => throw new NotSupportedException(); }
}

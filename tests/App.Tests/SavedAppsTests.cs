using System.IO.Compression;
using App.Core;
using App.Infrastructure;
using Xunit;
namespace App.Tests;
public sealed class SavedAppsTests:IDisposable {
 readonly string root=Path.Combine(Path.GetTempPath(),"iphone-saved-tests-"+Guid.NewGuid().ToString("N"));
 public SavedAppsTests()=>Directory.CreateDirectory(root);
 public void Dispose()=>Directory.Delete(root,true);
 ApplicationRecord Make(string version="1.0") {
  var path=Path.Combine(root,Guid.NewGuid()+".ipa");
  using(var zip=ZipFile.Open(path,ZipArchiveMode.Create)){using var w=new StreamWriter(zip.CreateEntry("Payload/Test.app/Info.plist").Open());w.Write($"<plist><dict><key>CFBundleIdentifier</key><string>com.example.saved</string><key>CFBundleShortVersionString</key><string>{version}</string><key>CFBundleDisplayName</key><string>Saved test</string></dict></plist>");}
  var app=IpaPackages.Inspect(path);app.AccountId="owner-A";app.AccountLabel="owner@example.invalid";app.StoreId="123";return app;
 }
 [Fact] public void ExportPreservesExactBytesAndSource() {
  var app=Make();var bytes=File.ReadAllBytes(app.Path);var target=Path.Combine(root,"Chosen app.ipa");IpaPackages.Export(app,target);
  Assert.Equal(bytes,File.ReadAllBytes(target));Assert.Equal(bytes,File.ReadAllBytes(app.Path));Assert.Equal(app.Version,IpaPackages.Inspect(target).Version);
 }
 [Fact] public void ExportDoesNotOverwriteWithoutApprovalAndCleansPartial() {
  var app=Make();var target=Path.Combine(root,"existing.ipa");File.WriteAllText(target,"existing-file");
  Assert.Throws<IOException>(()=>IpaPackages.Export(app,target));Assert.Equal("existing-file",File.ReadAllText(target));Assert.Empty(Directory.GetFiles(root,"*.partial"));
  IpaPackages.Export(app,target,true);Assert.Equal(File.ReadAllBytes(app.Path),File.ReadAllBytes(target));
 }
 [Fact] public void ExportRejectsWrongVersionBeforeTouchingDestination() {
  var app=Make();app.Version="9.0";var target=Path.Combine(root,"existing.ipa");File.WriteAllText(target,"existing-file");
  Assert.Throws<ManagerException>(()=>IpaPackages.Export(app,target,true));Assert.Equal("existing-file",File.ReadAllText(target));
 }
 [Fact] public void ExportToSameSourcePathDoesNotTruncateIt() { var app=Make();var bytes=File.ReadAllBytes(app.Path);IpaPackages.Export(app,app.Path,true);Assert.Equal(bytes,File.ReadAllBytes(app.Path)); }
 [Fact] public void ExportFilenameContainsNoPathSeparators() { var app=Make();app.Name="../CON:bad/name";app.Version="1/2";var name=IpaPackages.ExportName(app);Assert.EndsWith(".ipa",name);Assert.DoesNotContain("/",name);Assert.DoesNotContain(":",name); }
 [Fact] public void SavedCopySurvivesDeletingOriginalAndKeepsOwnership() {
  var source=Make();var saved=IpaPackages.Preserve(source,Path.Combine(root,"vault"));File.Delete(source.Path);
  Assert.True(File.Exists(saved.Path));Assert.Equal("1.0",IpaPackages.Inspect(saved.Path).Version);Assert.Equal(source.AccountId,saved.AccountId);Assert.Equal(source.AccountLabel,saved.AccountLabel);Assert.Equal("123",saved.StoreId);
 }
 [Fact] public void RepeatedSaveIsIdempotentAndVersionsStaySeparate() {
  var folder=Path.Combine(root,"vault");var one=Make();var first=IpaPackages.Preserve(one,folder);var repeat=IpaPackages.Preserve(one,folder);var second=IpaPackages.Preserve(Make("2.0"),folder);
  Assert.Equal(first.Path,repeat.Path);Assert.NotEqual(first.Path,second.Path);Assert.Equal(2,Directory.GetFiles(folder).Length);
 }
 [Theory][InlineData("com.other","1.0")][InlineData("com.example.saved","9.0")]
 public void DifferentAppOrVersionIsRejected(string bundle,string version) {
  var source=Make();source.BundleId=bundle;source.Version=version;var folder=Path.Combine(root,"vault");
  Assert.Throws<ManagerException>(()=>IpaPackages.Preserve(source,folder));Assert.False(Directory.Exists(folder));
 }
 [Fact] public void InstalledAppResolvesOnlyExactLocalVersion() {
  var older=Make();var newer=Make("2.0");var installed=new ApplicationRecord{BundleId=older.BundleId,Version="1.0"};
  Assert.Same(older,IpaPackages.FindLocalCopy(installed,new[]{newer,older}));File.Delete(older.Path);Assert.Null(IpaPackages.FindLocalCopy(installed,new[]{newer,older}));
 }
 [Fact] public void LibraryAppDoesNotSilentlyUseAnotherAccountCopy() {
  var local=Make();var selected=new ApplicationRecord{StoreId="123",AccountId="owner-B"};Assert.Null(IpaPackages.FindLocalCopy(selected,new[]{local}));
 }
}

using App.Core;
using App.Infrastructure;
using Xunit;
namespace App.Tests;
public sealed class LoginTests {
 [Fact] public void TerminalResultContainsOnlySuccessAndCountry() {
  var result=ConsoleLogin.ReadLoginResult("echoed-private-value\n\x1b[32m{\"success\":true,\"storefront\":\"TR\",\r\n\"email\":\"private@example.invalid\",\"token\":\"hidden-token\"}\x1b[0m");
  var info=StoreService.ParseJson(result);Assert.True(info.GetProperty("success").GetBoolean());Assert.Equal("tr",info.GetProperty("storefront").GetString());Assert.Equal(2,info.EnumerateObject().Count());Assert.DoesNotContain("private",result);Assert.DoesNotContain("token",result);
 }
 [Theory][InlineData("no confirmation")][InlineData("{\"success\":false}")][InlineData("Warning: could not save account\n{\"success\":true}")]
 public void ExitCodeAloneCannotConfirmLogin(string terminal)=>Assert.Throws<ManagerException>(()=>ConsoleLogin.ReadLoginResult(terminal));
 [Fact] public async Task LoginUsesOneNativeProcessAndSealsSession() {
  var root=Path.Combine(Path.GetTempPath(),"iphone-login-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  try {
   var tools=new ProbeTools();var store=new StoreService(tools,new(),new SecretStore(),root);
   var account=await store.Login(new("A","fixture@example.invalid",""),_=>Task.FromResult<string?>("test-value"),new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
   Assert.Equal(1,tools.FindCalls);Assert.Equal("tr",account.Region);Assert.Equal("A",account.Id);
   Assert.True(File.Exists(Path.Combine(root,"accounts","A",".ipatool","account.dpapi")));
   Assert.False(File.Exists(Path.Combine(root,"accounts","A",".ipatool","account")));
  } finally {Directory.Delete(root,true);}
 }
 sealed class ProbeTools:IToolManager {
  public int FindCalls;public string Find(string tool){FindCalls++;return Path.Combine(AppContext.BaseDirectory,"probe","ConsoleProbe.exe");}
  public string Diagnose()=>"";public Task Setup(IProgress<double> progress,CancellationToken ct)=>throw new NotSupportedException();
 }
}

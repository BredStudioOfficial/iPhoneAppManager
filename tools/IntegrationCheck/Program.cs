using App.Infrastructure;
using App.Core;
using System.IO;

if(args.Length==2&&args[0]=="--icons") {
    var data=Path.GetFullPath(args[1]);Directory.CreateDirectory(data);
    var store=new StoreService(new ToolManager(Path.Combine(data,"components")),new(),new SecretStore(),data);
    var installed=new ApplicationRecord{BundleId="com.apple.Music",Name="Installed test",Version="1.0"};
    var count=await store.FillIcons(new[]{installed},"ru",CancellationToken.None);
    if(count!=1||!File.Exists(installed.Icon)||installed.Version!="1.0")throw new Exception("Real Apple artwork lookup/cache failed.");
    var bitmap=new App.UI.AppIconConverter().Convert(installed.Icon,typeof(System.Windows.Media.ImageSource),null!,System.Globalization.CultureInfo.InvariantCulture) as System.Windows.Media.Imaging.BitmapSource;
    if(bitmap==null||bitmap.PixelWidth==0)throw new Exception("WPF could not decode the cached icon.");
    Console.WriteLine($"REAL_ARTWORK_OK bytes={new FileInfo(installed.Icon).Length}; WPF decoded={bitmap.PixelWidth}x{bitmap.PixelHeight}; installed version preserved");
    return;
}

if(args.Length!=1)throw new ArgumentException("Supply an isolated data directory.");
var root=Path.GetFullPath(args[0]);Directory.CreateDirectory(root);
var tools=new ToolManager(Path.Combine(root,"components"));
await tools.Setup(new Progress<double>(p=>Console.WriteLine($"Setup {p:N0}%")),CancellationToken.None);
Console.WriteLine("SETUP_OK");
Console.WriteLine(tools.Diagnose());
var prompts=0;var profile=Path.Combine(root,"login-cancel-probe");Directory.CreateDirectory(profile);
try {
    await ConsoleLogin.Run(tools.Find("ipatool"),["auth","login","-e","nobody@example.invalid","--format","json"],profile,title=>{Console.WriteLine("Prompt: "+title);prompts++;return Task.FromResult<string?>(null);},new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);
    throw new Exception("Expected cancellation before credentials.");
} catch(OperationCanceledException) when(prompts==1) {Console.WriteLine("REAL_IPATOOL_PROMPT_CANCEL_OK (no credentials or Apple login request)");}
var devices=await new DeviceService(tools,new ProcessRunner()).Scan(CancellationToken.None);
Console.WriteLine($"USB_SCAN_OK count={devices.Count}");

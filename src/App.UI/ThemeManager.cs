using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using System.Runtime.InteropServices;
namespace App.UI;
public static class ThemeManager
{
    public static string Mode {get;private set;}="Системная";
    public static bool IsLight {get;private set;}
    static bool listening;
    [StructLayout(LayoutKind.Sequential)]struct Margins{public int Left,Right,Top,Bottom;}
    [DllImport("dwmapi.dll")]static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref Margins margins);
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    public static void Apply(string mode) {
        Mode=mode;IsLight=mode=="Светлая"||mode=="Системная"&&SystemIsLight();
        if(System.Windows.Application.Current is not { } app)return;
        var palette=new ResourceDictionary{Source=new Uri("pack://application:,,,/iPhoneAppManager;component/Themes/Palette."+(IsLight?"Light":"Dark")+".xaml")};
        var merged=app.Resources.MergedDictionaries;
        var old=merged.FirstOrDefault(x=>x.Source?.OriginalString.Contains("Palette.")==true);
        if(old!=null)merged[merged.IndexOf(old)]=palette;else merged.Insert(0,palette);
        foreach(Window window in app.Windows)ApplyWindow(window);
        if(app.MainWindow?.Content is FrameworkElement content)Motion.Enter(content,200);
    }
    static bool SystemIsLight(){using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");return key?.GetValue("AppsUseLightTheme") is not int value||value!=0;}
    public static void Start(Window main) {
        ApplyWindow(main);
        if(listening)return;listening=true;SystemEvents.UserPreferenceChanged+=SystemThemeChanged;
        main.Closed+=(_,_)=>{SystemEvents.UserPreferenceChanged-=SystemThemeChanged;listening=false;};
    }
    static void SystemThemeChanged(object sender,UserPreferenceChangedEventArgs args){if(Mode=="Системная")System.Windows.Application.Current?.Dispatcher.BeginInvoke(()=>Apply(Mode));}
    public static void ApplyWindow(Window window) {
        var handle=new WindowInteropHelper(window).Handle;if(handle==IntPtr.Zero)return;
        try{int dark=IsLight?0:1;DwmSetWindowAttribute(handle,20,ref dark,4);if(Environment.OSVersion.Version.Build>=22000){int rounded=2;DwmSetWindowAttribute(handle,33,ref rounded,4);}if(Environment.OSVersion.Version.Build>=22621){int mica=2;if(DwmSetWindowAttribute(handle,38,ref mica,4)==0){var glass=new Margins{Left=-1,Right=-1,Top=-1,Bottom=-1};DwmExtendFrameIntoClientArea(handle,ref glass);if(HwndSource.FromHwnd(handle)?.CompositionTarget is { } target)target.BackgroundColor=System.Windows.Media.Colors.Transparent;if(System.Windows.Application.Current.Resources["BackgroundBrush"] is System.Windows.Media.SolidColorBrush brush)window.Background=new System.Windows.Media.SolidColorBrush(brush.Color){Opacity=.96};}}}catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
    }
}
public static class Motion
{
    public static readonly DependencyProperty EnabledProperty=DependencyProperty.RegisterAttached("Enabled",typeof(bool),typeof(Motion),new PropertyMetadata(false,Attach));
    public static void SetEnabled(DependencyObject o,bool value)=>o.SetValue(EnabledProperty,value);
    public static bool GetEnabled(DependencyObject o)=>(bool)o.GetValue(EnabledProperty);
    public static readonly DependencyProperty SceneProperty=DependencyProperty.RegisterAttached("Scene",typeof(bool),typeof(Motion),new PropertyMetadata(false,(o,e)=>{if(o is FrameworkElement f&&(bool)e.NewValue)f.IsVisibleChanged+=(_,_)=>{if(f.IsVisible)Enter(f,200);};}));
    public static void SetScene(DependencyObject o,bool value)=>o.SetValue(SceneProperty,value);
    public static bool GetScene(DependencyObject o)=>(bool)o.GetValue(SceneProperty);
    static Duration Duration(int ms)=>new(TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation?ms:0));
    public static void Enter(FrameworkElement element,int ms){if(!SystemParameters.ClientAreaAnimation)return;element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.55,1,Duration(ms)));}
    static void Attach(DependencyObject o,DependencyPropertyChangedEventArgs e){if(o is not System.Windows.Controls.Button b||!(bool)e.NewValue)return;b.RenderTransformOrigin=new Point(.5,.5);var scale=new System.Windows.Media.ScaleTransform(1,1);b.RenderTransform=scale;
        void Animate(double size,double opacity,int ms){if(!b.IsEnabled)return;scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,new DoubleAnimation(size,Duration(ms)));scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,new DoubleAnimation(size,Duration(ms)));b.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(opacity,Duration(ms)));}
        b.MouseEnter+=(_,_)=>Animate(1.015,.94,140);b.MouseLeave+=(_,_)=>Animate(1,1,140);b.PreviewMouseLeftButtonDown+=(_,_)=>Animate(.975,.84,90);b.PreviewMouseLeftButtonUp+=(_,_)=>Animate(b.IsMouseOver?1.015:1,1,100);b.PreviewKeyDown+=(_,e)=>{if(e.Key is System.Windows.Input.Key.Space or System.Windows.Input.Key.Enter)Animate(.975,.84,90);};b.PreviewKeyUp+=(_,_)=>Animate(1,1,100);
    }
}

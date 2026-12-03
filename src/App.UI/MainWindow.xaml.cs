using System.Windows;
using System.Windows.Controls;
using App.Core;

namespace App.UI;

public partial class MainWindow : Window
{
    readonly MainViewModel vm;
    readonly System.Windows.Threading.DispatcherTimer connectionTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    public MainWindow() { InitializeComponent(); Width=Math.Min(Width,SystemParameters.WorkArea.Width); Height=Math.Min(Height,SystemParameters.WorkArea.Height); SizeChanged+=(_,_)=>{var scale=Math.Min(1,Math.Min(Math.Max(1,ActualWidth-16)/1024,Math.Max(1,ActualHeight-40)/640));Shell.LayoutTransform=new System.Windows.Media.ScaleTransform(scale,scale);}; vm = new(); DataContext = vm; vm.Prompt = Prompt; vm.Confirm = ConfirmAction;vm.ExitForUpdate+=Close;vm.RequestAccountEntry+=()=>Dispatcher.BeginInvoke(new Action(()=>{AccountSettingsCard.BringIntoView();AppleIdEmailBox.Focus();AppleIdEmailBox.SelectAll();})); connectionTimer.Tick += async (_, _) => { await vm.CheckConnections(); await vm.TickManagement(); }; Loaded += async (_, _) => { ThemeManager.Start(this); await vm.Start(); connectionTimer.Start();await vm.CheckForUpdates(); }; Closing += (_, e) => { if (!vm.CanClose()) e.Cancel = true; }; Closed += (_, _) => { connectionTimer.Stop(); vm.Shutdown(); }; }
    void AppsSelected(object sender, SelectionChangedEventArgs e) { if (DataContext is MainViewModel model) model.SelectedApps = ((DataGrid)sender).SelectedItems.OfType<AppRow>().Select(r=>r.Source).ToList(); }
    void AppsSorting(object sender,DataGridSortingEventArgs e) { e.Handled=true; vm.SortRows(e.Column.SortMemberPath); foreach(var column in ((DataGrid)sender).Columns)column.SortDirection=column==e.Column?(vm.SortDescending?System.ComponentModel.ListSortDirection.Descending:System.ComponentModel.ListSortDirection.Ascending):null; }
    void FilesDragOver(object sender,DragEventArgs e){var files=e.Data.GetData(DataFormats.FileDrop) as string[];var valid=files?.Length>0&&files.All(p=>System.IO.Path.GetExtension(p).Equals(".ipa",StringComparison.OrdinalIgnoreCase));e.Effects=valid?DragDropEffects.Copy:DragDropEffects.None;DropOverlay.Visibility=valid?Visibility.Visible:Visibility.Collapsed;e.Handled=true;}
    void FilesDragLeave(object sender,DragEventArgs e){if(!IsMouseOver)DropOverlay.Visibility=Visibility.Collapsed;}
    async void FilesDrop(object sender,DragEventArgs e){DropOverlay.Visibility=Visibility.Collapsed;if(e.Data.GetData(DataFormats.FileDrop) is string[] files){e.Handled=true;await vm.ImportDropped(files);}}
    void PickIpa(object sender,RoutedEventArgs e)=>vm.Import.Execute(null);
    Task<bool> ConfirmAction(string message)=>Dispatcher.InvokeAsync(()=>{
        var dialog=new Window{Owner=this,Title="Подтверждение",Style=(Style)System.Windows.Application.Current.Resources[typeof(Window)],Width=480,Height=280,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        var panel=new StackPanel{Margin=new Thickness(24)};panel.Children.Add(new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,24)});var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};var ok=new Button{Content="Продолжить",IsDefault=true};ok.Click+=(_,_)=>dialog.DialogResult=true;buttons.Children.Add(ok);buttons.Children.Add(new Button{Content="Отмена",IsCancel=true});panel.Children.Add(buttons);dialog.Content=panel;dialog.ContentRendered+=(_,_)=>{ThemeManager.ApplyWindow(dialog);Motion.Enter(panel,220);};return dialog.ShowDialog()==true;
    }).Task;
    Task<string?> Prompt(string title, bool secret) => Dispatcher.InvokeAsync(() =>
    {
        var dialog = new Window { Owner = this, Title = title, Style = (Style)System.Windows.Application.Current.Resources[typeof(Window)], Width = 440, Height = 245, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var panel = new StackPanel { Margin = new Thickness(25) }; panel.Children.Add(new TextBlock { Text = title, FontSize = 20, Margin = new Thickness(0, 0, 0, 16) });
        var input = new PasswordBox(); panel.Children.Add(input); string? result = null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var ok = new Button { Content = "Продолжить", IsDefault = true }; ok.Click += (_, _) => { result = input.Password; input.Clear(); dialog.DialogResult = true; }; buttons.Children.Add(ok);
        var cancel = new Button { Content = "Отмена", IsCancel = true }; buttons.Children.Add(cancel); panel.Children.Add(buttons); dialog.Content = panel; dialog.Loaded += (_, _) => {input.Focus();ThemeManager.ApplyWindow(dialog);Motion.Enter(panel,220);}; dialog.ShowDialog(); return result;
    }).Task;
}

using System.Windows;
using System.Windows.Controls;
using App.Core;

namespace App.UI;

public partial class MainWindow : Window
{
    readonly MainViewModel vm;
    readonly System.Windows.Threading.DispatcherTimer connectionTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    public MainWindow() { InitializeComponent(); vm = new(); DataContext = vm; vm.Prompt = Prompt;vm.ExitForUpdate+=Close;vm.RequestAccountEntry+=()=>Dispatcher.BeginInvoke(new Action(()=>{AccountSettingsCard.BringIntoView();AppleIdEmailBox.Focus();AppleIdEmailBox.SelectAll();})); connectionTimer.Tick += async (_, _) => await vm.CheckConnections(); Loaded += async (_, _) => { await vm.Start(); connectionTimer.Start();await vm.CheckForUpdates(); }; Closing += (_, e) => { if (!vm.CanClose()) e.Cancel = true; }; Closed += (_, _) => { connectionTimer.Stop(); vm.Shutdown(); }; }
    void AppsSelected(object sender, SelectionChangedEventArgs e) { if (DataContext is MainViewModel model) model.SelectedApps = ((DataGrid)sender).SelectedItems.Cast<ApplicationRecord>().ToList(); }
    Task<string?> Prompt(string title, bool secret) => Dispatcher.InvokeAsync(() =>
    {
        var dialog = new Window { Owner = this, Title = title, Style = (Style)System.Windows.Application.Current.Resources[typeof(Window)], Width = 440, Height = 245, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var panel = new StackPanel { Margin = new Thickness(25) }; panel.Children.Add(new TextBlock { Text = title, FontSize = 20, Margin = new Thickness(0, 0, 0, 16) });
        var input = new PasswordBox(); panel.Children.Add(input); string? result = null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var ok = new Button { Content = "Продолжить", IsDefault = true }; ok.Click += (_, _) => { result = input.Password; input.Clear(); dialog.DialogResult = true; }; buttons.Children.Add(ok);
        var cancel = new Button { Content = "Отмена", IsCancel = true }; buttons.Children.Add(cancel); panel.Children.Add(buttons); dialog.Content = panel; dialog.Loaded += (_, _) => input.Focus(); dialog.ShowDialog(); return result;
    }).Task;
}

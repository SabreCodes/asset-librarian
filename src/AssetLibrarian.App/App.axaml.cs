using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using AssetLibrarian.App.ViewModels;
using AssetLibrarian.App.Views;

namespace AssetLibrarian.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel();
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.MainWindow.Opened += async (_, _) => await vm.CheckForUpdatesAsync();
            // The saved GitHub token's expiry (quiet when offline or when there's no token).
            desktop.MainWindow.Opened += async (_, _) => await vm.CheckTokenAsync();
            vm.Initialise();
            if (!vm.Settings.SetupDone) _ = vm.RunSetup();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

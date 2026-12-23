using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using System.Threading.Tasks;
using UniversalHost.Local;
using UniversalHost.Services;
using UniversalHost.Services.Localization;
using UniversalHost.Services.Mcp;
using UniversalHost.ViewModels;
using UniversalHost.Views;

namespace UniversalHost
{
    public partial class App : Application
    {
        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
            Loc.Apply(LocalUserFiles.Settings.Language);

#if DEBUG
            this.AttachDeveloperTools();
#endif
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var startup = StartupOptions.Parse(desktop.Args);
                var viewModel = new MainWindowViewModel();
                var mainWindow = new MainWindow
                {
                    DataContext = viewModel,
                };
                desktop.MainWindow = mainWindow;
                desktop.Exit += (_, _) => DesktopAccess.Instance.Shutdown();
                mainWindow.Opened += async (_, _) =>
                {
                    NotificationService.Register(mainWindow);
                    await Task.WhenAll(
                        viewModel.Factory.StartPage.LoadAsync(),
                        DesktopAccess.Instance.InitializeAsync(viewModel));

                    if (startup.Error != null)
                        NotificationService.Show(Strings.InvalidStartupArguments, startup.Error, NotificationType.Error);
                    else if (startup.ProjectPath != null)
                        await viewModel.OpenProjectAsync(startup.ProjectPath);
                };
            }

            base.OnFrameworkInitializationCompleted();
        }

    }
}

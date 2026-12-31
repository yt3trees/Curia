using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Curia.Helpers;
using Curia.Mac.Services;
using Curia.Mac.Views.Pages;
using Curia.Platform;
using Curia.Services;
using Curia.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Curia.Mac;

public partial class App : Application
{
    private ServiceProvider? _services;
    public IServiceProvider Services => _services ?? throw new InvalidOperationException("Services are not initialized.");

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ThemeResources.ApplyPalette(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Initialize(startSchedulers: true);
            var window = Services.GetRequiredService<MainWindow>();
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => _services?.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }

    internal void Initialize(bool startSchedulers)
    {
        MacEnvironment.Apply();
        AppUi.Platform = new AvaloniaUiPlatform();
        PdfText.Extractor = MacPdfText.ExtractAsync;

        var services = new ServiceCollection();
        services.AddCuriaCore();
        services.AddSingleton<ILocalizationService, MacLocalizationService>();
        services.AddSingleton<MacTrayService>();
        services.AddSingleton<ITrayService>(sp => sp.GetRequiredService<MacTrayService>());
        services.AddSingleton<MacHotkeyService>();
        services.AddSingleton<IHotkeyService>(sp => sp.GetRequiredService<MacHotkeyService>());
        services.AddSingleton<DashboardPage>();
        services.AddSingleton<EditorPage>();
        services.AddSingleton<WeeklySchedulePage>();
        services.AddSingleton<TimelinePage>();
        services.AddSingleton<MemoryPage>();
        services.AddSingleton<WikiPage>();
        services.AddSingleton<GitReposPage>();
        services.AddSingleton<AsanaSyncPage>();
        services.AddSingleton<AgentHubPage>();
        services.AddSingleton<AgentChatPage>();
        services.AddSingleton<SetupPage>();
        services.AddSingleton<SettingsPage>();
        services.AddSingleton<MainWindow>();
        _services = services.BuildServiceProvider();

        Services.GetRequiredService<ILocalizationService>()
            .ApplyLanguage(Services.GetRequiredService<ConfigService>().LoadSettings().Language);

        if (startSchedulers)
        {
            Services.GetRequiredService<MemoryService>().Start();
            Dispatcher.UIThread.Post(StartBackgroundSchedulers, DispatcherPriority.ContextIdle);
        }
    }

    private void StartBackgroundSchedulers()
    {
        var sp = Services;
        sp.GetRequiredService<StandupGeneratorService>().StartScheduler();
        sp.GetRequiredService<SilenceAlertService>().StartScheduler();
        sp.GetRequiredService<AsanaSyncViewModel>().StartScheduler();
        _ = sp.GetRequiredService<ProposalInboxService>().InitializeAsync();
        sp.GetRequiredService<ProposalSchedulerService>().StartScheduler();
        sp.GetRequiredService<ScheduleNotificationService>().Start();
        sp.GetRequiredService<MeetingFollowupService>().Start();
        _ = sp.GetRequiredService<PomodoroService>().ArchiveOldLogsAsync();
        // 自動更新 (UpdateService) は Windows の更新プログラム専用なので、ここでは開始しない
    }
}

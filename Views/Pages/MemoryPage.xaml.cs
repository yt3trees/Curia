using System.Windows;
using Curia.Services;
using Curia.ViewModels;

namespace Curia.Views.Pages;

public partial class MemoryPage : System.Windows.Controls.UserControl
{
    public MemoryPage(MemoryViewModel vm, MemoryService memory)
    {
        InitializeComponent();
        DataContext = vm;
        vm.OpenEditor = (p, file) => (Window.GetWindow(this) as MainWindow)?.NavigateToEditorAndOpenFile(p, file);
        vm.OpenWiki = p => (Window.GetWindow(this) as MainWindow)?.NavigateToProjectWiki(p);
        Loaded += async (_, _) => { if (vm.Project == null) await vm.OpenAsync(); };
        memory.Refreshed += () => Dispatcher.InvokeAsync(() => { if (IsVisible) vm.AutoRefresh(); });
    }
}

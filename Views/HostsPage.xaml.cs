using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ZapretFK.ViewModels;

namespace ZapretFK.Views;

public sealed partial class HostsPage : Page
{
    private ElementTheme _lastAppliedTheme = ElementTheme.Default;

    public MainViewModel ViewModel => App.MainViewModel;

    public HostsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => OnPageActivated();
        ActualThemeChanged += (_, _) => DispatcherQueue?.TryEnqueue(RefreshEditorTheme);
    }

    public void OnPageActivated()
    {
        if (!ViewModel.HostsHasUnsavedChanges)
        {
            ViewModel.LoadHostsFromSystem();
        }
        if (_lastAppliedTheme != ActualTheme)
        {
            RefreshEditorTheme();
        }
    }

    private void RefreshEditorTheme()
    {
        _lastAppliedTheme = ActualTheme;
        if (HostsEditorBox != null)
        {
            HostsEditorBox.RequestedTheme = ActualTheme == ElementTheme.Light ? ElementTheme.Dark : ElementTheme.Light;
            HostsEditorBox.RequestedTheme = ActualTheme;
            HostsEditorBox.Foreground = App.GetThemeBrush("TextFillColorPrimaryBrush");
        }
    }
}

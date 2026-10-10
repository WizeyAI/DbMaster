using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using DbMaster.App.ViewModels;

namespace DbMaster.App.Views;

public partial class MainWindow : Window
{
    /// <summary>Toolbar buttons contributed by later phases (admin, tools...).</summary>
    public static ObservableCollection<ViewModels.ToolbarItem> ToolbarExtensions { get; } = new();
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        InitSplit();
        InitTabStrips();
        InitMenu();
        ApplyBackdrop();
        Services.AppServices.SettingsChanged += ApplyBackdrop;
        Closed += (_, _) => Services.AppServices.SettingsChanged -= ApplyBackdrop;
        DataContextChanged += (_, _) => ApplyKeymap();
        Services.AppServices.SettingsChanged += ApplyKeymap;
        Closed += (_, _) => Services.AppServices.SettingsChanged -= ApplyKeymap;
        Closing += async (_, e) =>
        {
            if (_closing || DataContext is not MainViewModel vm) return;
            e.Cancel = true;
            _closing = true;
            await vm.ShutdownAsync();
            Close();
        };
    }

    /// <summary>Mica on Windows 11 (when enabled): the chrome becomes transparent so the backdrop shows through,
    /// while documents keep their solid layer. Elsewhere, or when off, everything stays solid.</summary>
    private void ApplyBackdrop()
    {
        bool want = Services.AppServices.Settings.UseMica && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        TransparencyLevelHint = want
            ? new[] { WindowTransparencyLevel.Mica, WindowTransparencyLevel.None }
            : new[] { WindowTransparencyLevel.None };
        UpdateChrome();
    }

    private void UpdateChrome()
    {
        bool mica = ActualTransparencyLevel == WindowTransparencyLevel.Mica;
        if (mica)
        {
            Background = Avalonia.Media.Brushes.Transparent;
            Resources["Chrome"] = Avalonia.Media.Brushes.Transparent;
        }
        else
        {
            ClearValue(BackgroundProperty);
            Resources.Remove("Chrome");
        }
    }

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty) UpdateChrome();
    }

    private void ApplyKeymap()
    {
        if (DataContext is MainViewModel vm) Services.Keymap.Apply(this, vm);
    }

    private void OnToolbarItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Control { Tag: ViewModels.ToolbarItem item } && DataContext is MainViewModel vm) item.Click?.Invoke(vm);
    }

    private void OnTabPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { Tag: DocumentViewModel doc } || DataContext is not MainViewModel vm) return;
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsLeftButtonPressed || props.IsRightButtonPressed) vm.ActiveDocument = doc;
    }

    private void OnTabReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control { Tag: DocumentViewModel doc } || DataContext is not MainViewModel vm) return;
        if (e.InitialPressMouseButton == MouseButton.Middle) _ = vm.CloseDocumentAsync(doc);
    }
}

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Views;

/// <summary>
/// Connection editor. Password boxes cannot be bound in WPF, so the two secrets are synced with the view model here
/// (both ways: pasting a URL fills the password).
/// </summary>
public partial class ConnectionDialog : Window
{
    private ConnectionEditorViewModel? _vm;
    private bool _syncing;

    public ConnectionDialog()
    {
        InitializeComponent();
        UiKit.PrepareWindow(this);
        PasswordInput.PasswordChanged += (_, _) => Push(() => _vm!.Password = PasswordInput.Password);
        SshSecretInput.PasswordChanged += (_, _) => Push(() => _vm!.SshSecret = SshSecretInput.Password);
        DataContextChanged += (_, _) => Attach(DataContext as ConnectionEditorViewModel);
        Closed += (_, _) => Attach(null);
    }

    private void Push(Action set)
    {
        if (_syncing || _vm == null) return;
        _syncing = true;
        try { set(); } finally { _syncing = false; }
    }

    private void Attach(ConnectionEditorViewModel? vm)
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        _vm = vm;
        if (vm == null) return;
        vm.PropertyChanged += OnVmChanged;
        Pull(PasswordInput, vm.Password);
        Pull(SshSecretInput, vm.SshSecret);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm == null) return;
        if (e.PropertyName == nameof(ConnectionEditorViewModel.Password)) Pull(PasswordInput, _vm.Password);
        else if (e.PropertyName == nameof(ConnectionEditorViewModel.SshSecret)) Pull(SshSecretInput, _vm.SshSecret);
    }

    private void Pull(PasswordBox box, string value)
    {
        if (_syncing || box.Password == value) return;
        _syncing = true;
        try { box.Password = value; } finally { _syncing = false; }
    }
}

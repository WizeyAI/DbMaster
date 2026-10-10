using Avalonia.Controls;
using DbMaster.App.ViewModels;

namespace DbMaster.App.Views;

public partial class ObjectDocumentView : UserControl
{
    public ObjectDocumentView() => InitializeComponent();

    protected ObjectDocumentViewModel? Vm => DataContext as ObjectDocumentViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is not { } vm) return;
        DdlEditor.Text = vm.Ddl;
        DdlEditor.IsReadOnly = !vm.IsEditable;
        vm.PropertyChanged += (_, p) =>
        {
            if (p.PropertyName == nameof(ObjectDocumentViewModel.Ddl)) DdlEditor.Text = vm.Ddl;
            if (p.PropertyName == nameof(ObjectDocumentViewModel.IsEditable)) DdlEditor.IsReadOnly = !vm.IsEditable;
        };
        OnAttachedVm(vm);
    }

    protected virtual void OnAttachedVm(ObjectDocumentViewModel vm) { }
}

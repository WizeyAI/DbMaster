using System.Windows.Controls;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Views;

public partial class ObjectDocumentView : UserControl
{
    public ObjectDocumentView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => { if (Vm is { } vm) Attach(vm); };
    }

    protected ObjectDocumentViewModel? Vm => DataContext as ObjectDocumentViewModel;
    private ObjectDocumentViewModel? _attached;

    private void Attach(ObjectDocumentViewModel vm)
    {
        if (_attached == vm) return;
        _attached = vm;
        DdlEditor.Text = vm.Ddl;
        DdlEditor.IsReadOnly = !vm.IsEditable;
        vm.EditorText = () => DdlEditor.Text;
        DdlEditor.SaveRequested += (_, _) => { if (vm.IsEditable) vm.ApplyCommand.Execute(null); };
        DdlEditor.RunAllRequested += (_, _) => { if (vm.IsEditable) vm.ApplyCommand.Execute(null); };
        DdlEditor.TextChanged += (_, _) => { if (vm.IsEditable && DdlEditor.Text != vm.Ddl) vm.IsDirty = true; };
        vm.PropertyChanged += (_, p) =>
        {
            if (p.PropertyName == nameof(ObjectDocumentViewModel.Ddl)) DdlEditor.Text = vm.Ddl;
            if (p.PropertyName == nameof(ObjectDocumentViewModel.IsEditable)) DdlEditor.IsReadOnly = !vm.IsEditable;
        };
        OnAttachedVm(vm);
    }

    protected virtual void OnAttachedVm(ObjectDocumentViewModel vm) { }
}

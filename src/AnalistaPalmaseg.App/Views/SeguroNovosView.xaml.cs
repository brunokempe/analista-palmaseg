using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AnalistaPalmaseg.App.ViewModels;
using AnalistaPalmaseg.Core.Models;

namespace AnalistaPalmaseg.App.Views;

public partial class SeguroNovosView : UserControl
{
    public SeguroNovosView() => InitializeComponent();

    // Duplo clique só abre o registro quando acontece sobre uma linha (não no cabeçalho/área vazia).
    private void MainGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var origem = e.OriginalSource as DependencyObject;
        while (origem != null && origem is not DataGridRow)
            origem = origem is Visual or Visual3D ? VisualTreeHelper.GetParent(origem) : LogicalTreeHelper.GetParent(origem);
        if (origem is DataGridRow { Item: SeguroNovo reg } && DataContext is SeguroNovosViewModel vm)
            vm.AbrirRegistroCommand.Execute(reg);
    }
}

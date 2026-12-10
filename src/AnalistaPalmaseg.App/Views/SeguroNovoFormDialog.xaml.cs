using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AnalistaPalmaseg.App.Views;

// Modal centralizado do formulário de Seguro Novo — aberto pelo SeguroNovosViewModel
// (botão Novo ou duplo clique no grid), com o próprio ViewModel como DataContext.
public partial class SeguroNovoFormDialog : Window
{
    public SeguroNovoFormDialog()
    {
        InitializeComponent();
        // Limita a altura à área útil da tela; o conteúdo rola dentro do modal.
        MaxHeight = SystemParameters.WorkArea.Height * 0.92;
    }

    private void DecimalField_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, tb.SelectAll);
    }
}

using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AnalistaPalmaseg.App.ViewModels;

namespace AnalistaPalmaseg.App.Views;

public partial class AssistenteNfseView : UserControl
{
    public AssistenteNfseView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is AssistenteNfseViewModel antigo) antigo.Mensagens.CollectionChanged -= Rolar;
            if (e.NewValue is AssistenteNfseViewModel novo) novo.Mensagens.CollectionChanged += Rolar;
        };
        Loaded += (_, _) => PerguntaBox.Focus();
    }

    private void Rolar(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() => Conversa.ScrollToEnd(), System.Windows.Threading.DispatcherPriority.Background);

    /// <summary>Enter envia; Shift+Enter quebra a linha.</summary>
    private void PerguntaBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        if (DataContext is AssistenteNfseViewModel vm && vm.EnviarCommand.CanExecute(null)) vm.EnviarCommand.Execute(null);
    }
}

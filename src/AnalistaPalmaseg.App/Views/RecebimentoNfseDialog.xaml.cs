using System.Globalization;
using System.Windows;

namespace AnalistaPalmaseg.App.Views;

/// <summary>Data, valor e observação do recebimento de uma nota.</summary>
public partial class RecebimentoNfseDialog : Window
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    public DateTime Data { get; private set; }
    public decimal Valor { get; private set; }
    public string? Observacao { get; private set; }

    public RecebimentoNfseDialog(string prompt, decimal valorSugerido)
    {
        InitializeComponent();
        PromptText.Text = prompt;
        DataBox.SelectedDate = DateTime.Today;
        DataBox.DisplayDateEnd = DateTime.Today;
        ValorBox.Text = valorSugerido.ToString("N2", PtBr);
        Loaded += (_, _) => { ValorBox.Focus(); ValorBox.SelectAll(); };
    }

    private void OK_Click(object sender, RoutedEventArgs e)
    {
        var texto = ValorBox.Text.Replace("R$", "").Trim();
        if (DataBox.SelectedDate is not { } data || data.Date > DateTime.Today)
        {
            Erro("Informe a data (não pode ser futura).");
            return;
        }
        if (!decimal.TryParse(texto, NumberStyles.Number, PtBr, out var valor) || valor <= 0)
        {
            Erro("Informe o valor recebido, ex.: 1.290,40.");
            return;
        }
        Data = data.Date;
        Valor = valor;
        Observacao = string.IsNullOrWhiteSpace(ObservacaoBox.Text) ? null : ObservacaoBox.Text.Trim();
        DialogResult = true;
    }

    private void Erro(string msg)
    {
        ErroText.Text = msg;
        ErroText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

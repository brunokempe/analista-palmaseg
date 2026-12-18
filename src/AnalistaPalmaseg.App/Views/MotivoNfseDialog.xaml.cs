using System.Windows;

namespace AnalistaPalmaseg.App.Views;

/// <summary>Pede o código e a descrição do motivo (cancelamento ou substituição de NFS-e).</summary>
public partial class MotivoNfseDialog : Window
{
    private readonly bool _descricaoObrigatoria;

    public string Codigo { get; private set; } = string.Empty;
    public string Motivo { get; private set; } = string.Empty;

    /// <param name="descricaoObrigatoria">Se false, a descrição só é exigida para o código "99"/"9" (outros).</param>
    public MotivoNfseDialog(string titulo, string prompt, IReadOnlyList<KeyValuePair<string, string>> motivos,
        string textoConfirmar, bool descricaoObrigatoria)
    {
        InitializeComponent();
        Title = titulo;
        PromptText.Text = prompt;
        OkButton.Content = textoConfirmar;
        CodigoBox.ItemsSource = motivos;
        CodigoBox.SelectedIndex = 0;
        _descricaoObrigatoria = descricaoObrigatoria;
        Loaded += (_, _) => MotivoBox.Focus();
    }

    private void OK_Click(object sender, RoutedEventArgs e)
    {
        var codigo = CodigoBox.SelectedValue as string ?? string.Empty;
        var texto = MotivoBox.Text.Trim();
        var exige = _descricaoObrigatoria || codigo is "99" or "9";
        if (codigo.Length == 0 || (exige && texto.Length < 15) || (texto.Length is > 0 and < 15))
        {
            ErroText.Text = codigo.Length == 0
                ? "Escolha o motivo."
                : "Descreva o motivo com pelo menos 15 caracteres.";
            ErroText.Visibility = Visibility.Visible;
            return;
        }
        Codigo = codigo;
        Motivo = texto;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

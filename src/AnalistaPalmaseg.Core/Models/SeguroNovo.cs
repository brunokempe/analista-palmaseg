using System.ComponentModel;
using System.ComponentModel.DataAnnotations.Schema;

namespace AnalistaPalmaseg.Core.Models;

public class SeguroNovo : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public int Id { get; set; }
    public DateTime? Vigencia { get; set; }
    public string Segurado { get; set; } = string.Empty;
    public string Cia { get; set; } = string.Empty;
    public string Segmento { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Financeiro { get; set; } = string.Empty;
    public decimal? Pl { get; set; }
    public decimal? Fator { get; set; }
    public decimal? Valor { get; set; }
    public decimal? PremioTotal { get; set; }
    public string FormaPagamento { get; set; } = string.Empty;
    public int? Parcelas { get; set; }

    private bool _assinaturaFeita;
    public bool AssinaturaFeita
    {
        get => _assinaturaFeita;
        set { if (_assinaturaFeita == value) return; _assinaturaFeita = value; PropertyChanged?.Invoke(this, new(nameof(AssinaturaFeita))); NotificarCorEmissao(); }
    }

    private bool _seguroEmitido;
    public bool SeguroEmitido
    {
        get => _seguroEmitido;
        set { if (_seguroEmitido == value) return; _seguroEmitido = value; PropertyChanged?.Invoke(this, new(nameof(SeguroEmitido))); NotificarCorEmissao(); }
    }

    private bool _enviadoAssinatura;
    public bool EnviadoAssinatura
    {
        get => _enviadoAssinatura;
        set { if (_enviadoAssinatura == value) return; _enviadoAssinatura = value; PropertyChanged?.Invoke(this, new(nameof(EnviadoAssinatura))); NotificarCorEmissao(); }
    }

    // Cor de destaque na tela de Emissão — ver CorEmissaoHelper.
    [NotMapped]
    public CorEmissao CorEmissao => CorEmissaoHelper.Calcular(EnviadoAssinatura, AssinaturaFeita, SeguroEmitido, Vigencia);

    private void NotificarCorEmissao()
    {
        PropertyChanged?.Invoke(this, new(nameof(CorEmissao)));
        PropertyChanged?.Invoke(this, new(nameof(CorSeguroNovo)));
        PropertyChanged?.Invoke(this, new(nameof(Situacao)));
    }

    // Situação (mesma lógica da Renovação): ainda em tratativa com o cliente = Pendente;
    // as demais são finalizadas, separadas entre emitidas e ainda não emitidas.
    public const string SituacaoPendente = "Pendente";
    public const string SituacaoFinalizadaNaoEmitida = "Finalizada não emitida";
    public const string SituacaoFinalizadaEmitida = "Finalizada emitida";

    private static readonly HashSet<string> StatusPendentes = new(StringComparer.Ordinal)
        { "", "Para contato", "Agendado", "Procurado" };

    // Negócio perdido/encerrado: não segue para assinatura nem emissão.
    private static readonly HashSet<string> StatusPerdidos = new(StringComparer.Ordinal)
        { "Fechado em outro", "Não fechado", "Recusado", "Cancelado" };

    [NotMapped]
    public string Situacao =>
        StatusPendentes.Contains((StatusSeguro ?? string.Empty).Trim()) ? SituacaoPendente
        : SeguroEmitido || StatusSeguro == "Emitido" ? SituacaoFinalizadaEmitida
        : SituacaoFinalizadaNaoEmitida;

    // Cor na tela de Seguros Novos: só para negócios fechados que seguem para assinatura e
    // emissão — pendentes e perdidos ficam sem destaque.
    [NotMapped]
    public CorEmissao CorSeguroNovo =>
        Situacao == SituacaoPendente || StatusPerdidos.Contains(StatusSeguro ?? string.Empty)
            ? CorEmissao.Nenhuma
            : CorEmissao;

    public int BoletosGerados { get; set; }
    public string? ObservacaoBoletos { get; set; }
    public string Observacao { get; set; } = string.Empty;
    public string Origem { get; set; } = string.Empty;
    public string StatusSeguro { get; set; } = string.Empty;
    public DateTime CriadoEm { get; set; } = DateTime.Now;
    public string? CriadoPor { get; set; }
    public string? EmitidoPor { get; set; }

    [NotMapped]
    public decimal? ComissaoValor =>
        Valor.HasValue && Fator.HasValue
            ? Math.Round(Valor.Value * Fator.Value / 100m, 2)
            : null;

    // Endosso segue regra de renovação (3-6%) — percentual definido externamente pelo MetaService
    [NotMapped]
    public decimal PercentualComissaoColab { get; set; } = -1m;

    [NotMapped]
    public decimal PercentualComissaoColabEfetivo =>
        PercentualComissaoColab >= 0
            ? PercentualComissaoColab
            : Status switch { "Prospecção" => 15m, "Endosso" => 0m, _ => 10m };

    [NotMapped]
    public decimal ComissaoColab =>
        ComissaoValor.HasValue
            ? Math.Round(ComissaoValor.Value * PercentualComissaoColabEfetivo / 100m, 2)
            : 0m;
}

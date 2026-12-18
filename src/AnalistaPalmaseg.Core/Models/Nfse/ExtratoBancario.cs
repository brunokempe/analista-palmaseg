namespace AnalistaPalmaseg.Core.Models;

/// <summary>Um arquivo OFX importado (extrato da conta onde caem as comissões).</summary>
public class ImportacaoOfx
{
    public int Id { get; set; }
    /// <summary>CNPJ dono da conta (as notas dele são as candidatas na conciliação).</summary>
    public int EmissorId { get; set; }
    public EmissorNfse? Emissor { get; set; }

    public string NomeArquivo { get; set; } = string.Empty;
    public string HashArquivo { get; set; } = string.Empty;
    public string? Banco { get; set; }
    public string? Conta { get; set; }
    public DateTime? PeriodoDe { get; set; }
    public DateTime? PeriodoAte { get; set; }

    public int QtdeLancamentos { get; set; }
    public int QtdeNovos { get; set; }
    public int QtdeConciliados { get; set; }

    public DateTime ImportadoEm { get; set; }
    public string? ImportadoPor { get; set; }
}

public enum SituacaoLancamento { Pendente = 0, Conciliado = 1, Ignorado = 2 }

/// <summary>Crédito do extrato bancário. Débitos não são guardados (não pagam nota).</summary>
public class LancamentoBancario
{
    public long Id { get; set; }
    public int ImportacaoId { get; set; }
    public ImportacaoOfx? Importacao { get; set; }
    public int EmissorId { get; set; }

    public string? Conta { get; set; }
    /// <summary>Id do lançamento dado pelo banco (FITID): evita duplicar quando extratos se sobrepõem.</summary>
    public string FitId { get; set; } = string.Empty;
    public DateTime Data { get; set; }
    public decimal Valor { get; set; }
    public string Descricao { get; set; } = string.Empty;
    public string? Documento { get; set; }

    public SituacaoLancamento Situacao { get; set; }
    public int? NotaId { get; set; }
    public NotaFiscalServico? Nota { get; set; }
    /// <summary>"Automática" ou o usuário que vinculou.</summary>
    public string? ConciliadoPor { get; set; }
    public DateTime? ConciliadoEm { get; set; }
}

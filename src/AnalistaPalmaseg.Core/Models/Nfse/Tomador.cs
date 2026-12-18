namespace AnalistaPalmaseg.Core.Models;

public enum TipoPessoa { Fisica = 1, Juridica = 2 }

public enum OrigemTomador { Manual = 0, Automatica = 1 }

/// <summary>
/// Tomador da NFS-e, PF ou PJ. Premissa (P1 em aberto): pode ser o segurado ou a seguradora;
/// o modelo não assume nenhum dos dois. Quando PF, tenta se ligar ao <see cref="Cliente"/> pelo CPF.
/// </summary>
public class Tomador
{
    public int Id { get; set; }
    public TipoPessoa TipoPessoa { get; set; } = TipoPessoa.Fisica;

    /// <summary>CPF ou CNPJ, só dígitos. Único.</summary>
    public string Documento { get; set; } = string.Empty;
    public string Nome { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Telefone { get; set; }

    public string? Cep { get; set; }
    public string? Logradouro { get; set; }
    public string? Numero { get; set; }
    public string? Complemento { get; set; }
    public string? Bairro { get; set; }
    public string? CodigoMunicipioIbge { get; set; }
    public string? Municipio { get; set; }
    public string? Uf { get; set; }

    public int? ClienteId { get; set; }
    public int? SeguradoraId { get; set; }

    public OrigemTomador Origem { get; set; } = OrigemTomador.Manual;
    public DateTime CriadoEm { get; set; } = DateTime.Now;
    public DateTime? AtualizadoEm { get; set; }

    public string DocumentoFormatado => Utils.DocumentoFiscal.Formatar(Documento);
}

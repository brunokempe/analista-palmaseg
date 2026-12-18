namespace AnalistaPalmaseg.Core.Models;

/// <summary>
/// Alíquotas informadas todo mês para o emissor. Sem a linha da competência, a emissão fica bloqueada.
/// Premissa (P2 em aberto): <see cref="AliquotaTributosSimples"/> é a alíquota efetiva do Simples
/// (vai em pTotTribSN e alimenta "tributos estimados"); <see cref="AliquotaIss"/> é a do ISSQN (pAliq).
/// </summary>
public class AliquotaMensal
{
    public int Id { get; set; }
    public int EmissorId { get; set; }
    public EmissorNfse? Emissor { get; set; }

    public int Ano { get; set; }
    public int Mes { get; set; }

    /// <summary>Percentual (ex.: 2,00 = 2%).</summary>
    public decimal AliquotaIss { get; set; }

    /// <summary>Percentual efetivo do Simples Nacional / tributos aproximados (ex.: 1,00 = 1%).</summary>
    public decimal AliquotaTributosSimples { get; set; }

    public DateTime InformadaEm { get; set; } = DateTime.Now;
    public string? InformadaPor { get; set; }
}

namespace AnalistaPalmaseg.Core.Models;

/// <summary>Ambiente da NFS-e Nacional (tpAmb).</summary>
public enum AmbienteNfse { Producao = 1, Homologacao = 2 }

/// <summary>Situação perante o Simples Nacional (opSimpNac).</summary>
public enum OpcaoSimplesNacional
{
    NaoOptante = 1,
    Mei = 2,
    MeEpp = 3,
}

/// <summary>
/// CNPJ que emite NFS-e (a corretora ou uma filial). O plano permite até
/// <see cref="Services.Nfse.NfseRegras.LimiteEmissores"/> emissores ativos.
/// </summary>
public class EmissorNfse
{
    public int Id { get; set; }
    public string Cnpj { get; set; } = string.Empty;          // só dígitos
    public string RazaoSocial { get; set; } = string.Empty;
    public string? NomeFantasia { get; set; }
    public string? InscricaoMunicipal { get; set; }

    /// <summary>Código IBGE (7 dígitos) do município do emissor — cLocEmi e local de prestação padrão.</summary>
    public string CodigoMunicipioIbge { get; set; } = string.Empty;
    public string? Municipio { get; set; }
    public string? Uf { get; set; }
    public string? Cep { get; set; }
    public string? Logradouro { get; set; }
    public string? Numero { get; set; }
    public string? Complemento { get; set; }
    public string? Bairro { get; set; }
    public string? Telefone { get; set; }
    public string? Email { get; set; }

    public OpcaoSimplesNacional OpcaoSimplesNacional { get; set; } = OpcaoSimplesNacional.MeEpp;

    /// <summary>regEspTrib — 0 = nenhum. Mantido numérico para seguir a tabela nacional.</summary>
    public int RegimeEspecialTributacao { get; set; }

    public AmbienteNfse Ambiente { get; set; } = AmbienteNfse.Homologacao;

    /// <summary>Série da DPS (até 5 dígitos).</summary>
    public string SerieDps { get; set; } = "1";

    /// <summary>Próximo número de DPS a usar nesta série (reservado atomicamente ao enfileirar).</summary>
    public long ProximoNumeroDps { get; set; } = 1;

    public bool Ativo { get; set; } = true;
    public DateTime CriadoEm { get; set; } = DateTime.Now;
    public DateTime? AtualizadoEm { get; set; }

    public CertificadoEmissor? Certificado { get; set; }
}

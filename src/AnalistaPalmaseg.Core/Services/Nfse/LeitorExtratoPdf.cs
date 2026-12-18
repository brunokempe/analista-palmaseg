using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>
/// Lê o extrato de comissão direto do texto do PDF, sem IA e sem chave de API.
/// Acha a tabela pelos títulos das colunas (Segurado, Apólice, Prêmio, Comissão...) e distribui cada palavra
/// na coluna cujo título está mais perto na horizontal. Sem cabeçalho reconhecido, cai numa leitura por
/// linha (apólice + último valor da linha) e avisa para conferir. PDF escaneado (só imagem) não tem texto: avisa.
/// </summary>
public class ExtratorExtratoLocal : IExtratorExtrato
{
    public const int TamanhoMaximoPdf = 20 * 1024 * 1024;
    public const string NomeLeitor = "Leitor local de PDF";

    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    public Task<ExtratoLido> LerAsync(byte[] pdf, CancellationToken ct = default)
    {
        if (pdf.Length == 0 || !pdf.AsSpan(0, Math.Min(5, pdf.Length)).SequenceEqual("%PDF-"u8))
            throw new InvalidOperationException("O arquivo não é um PDF.");
        if (pdf.Length > TamanhoMaximoPdf)
            throw new InvalidOperationException($"PDF muito grande ({pdf.Length / 1024 / 1024} MB). O limite é {TamanhoMaximoPdf / 1024 / 1024} MB.");

        List<List<Linha>> paginas;
        try
        {
            using var doc = PdfDocument.Open(pdf);
            paginas = doc.GetPages().Select(p => { ct.ThrowIfCancellationRequested(); return Linhas(p); }).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not InvalidOperationException)
        {
            throw new InvalidOperationException($"Não foi possível abrir o PDF ({ex.Message}). Se ele tiver senha, salve uma cópia sem senha.");
        }

        if (paginas.All(p => p.Count == 0))
            throw new InvalidOperationException(
                "O PDF não tem texto (parece escaneado, só imagem). Peça à seguradora o extrato em PDF original ou em planilha.");

        return Task.FromResult(Ler(paginas));
    }

    // ── Leitura ───────────────────────────────────────────────────────

    internal static ExtratoLido Ler(List<List<Linha>> paginas)
    {
        var todas = paginas.SelectMany(p => p).ToList();
        var avisos = new List<string>();
        var linhas = new List<LinhaExtratoLida>();
        Colunas? colunas = null;
        var semCabecalho = false;
        decimal? total = null;

        foreach (var pagina in paginas)
        {
            LinhaExtratoLida? anterior = null;
            var naTabela = false;
            foreach (var l in pagina)
            {
                if (Colunas.Detectar(l) is { } c) { colunas = c; naTabela = true; anterior = null; continue; }

                if (EhTotal(l))
                {
                    total ??= ValorTotal(l, colunas);
                    naTabela = false;
                    continue;
                }

                if (colunas is not null && (naTabela || paginas.IndexOf(pagina) > 0))
                {
                    var lida = colunas.Ler(l);
                    if (lida is not null) { linhas.Add(lida); anterior = lida; naTabela = true; continue; }
                    // Linha sem valor logo abaixo de um lançamento: continuação do nome do segurado.
                    if (anterior is not null && colunas.SoTextoNoSegurado(l) is { } resto)
                    {
                        var completo = anterior with { Segurado = $"{anterior.Segurado} {resto}".Trim() };
                        linhas[^1] = completo;
                        anterior = completo;
                    }
                }
            }
        }

        if (colunas is null)
        {
            semCabecalho = true;
            foreach (var l in todas)
                if (!EhTotal(l) && LinhaSemCabecalho(l) is { } lida) linhas.Add(lida);
            total ??= todas.Where(EhTotal).Select(l => ValorTotal(l, null)).FirstOrDefault(v => v is not null);
        }

        if (semCabecalho && linhas.Count > 0)
            avisos.Add("Não achei o cabeçalho da tabela (Segurado, Apólice, Comissão...). Li cada linha pegando o último valor " +
                       "como comissão: confira linha a linha com o PDF.");
        if (linhas.Count == 0)
            avisos.Add("Nenhum lançamento de comissão reconhecido no PDF. Envie o arquivo para ajustarmos o leitor a este modelo de extrato.");
        if (colunas is { Comissao: null })
            avisos.Add("A tabela não tem uma coluna de comissão identificável.");
        var soma = linhas.Sum(x => x.ValorComissao);
        if (total is { } t && linhas.Count > 0 && Math.Abs(t - soma) > 0.05m)
            avisos.Add($"A soma das linhas lidas ({soma.ToString("C", Br)}) não fecha com o total impresso ({t.ToString("C", Br)}): " +
                       "pode ter linha que o leitor não reconheceu.");

        var (seguradora, cnpj) = Seguradora(todas);
        var (de, ate) = Periodo(todas);
        return new ExtratoLido(seguradora, cnpj, NumeroExtrato(todas), DataExtrato(todas), de, ate, total,
            linhas, avisos, NomeLeitor);
    }

    private static LinhaExtratoLida? LinhaSemCabecalho(Linha l)
    {
        var valores = l.Palavras.Select(p => Dinheiro(p.Texto)).Where(v => v is not null).Select(v => v!.Value).ToList();
        var apolice = l.Palavras.Select(p => p.Texto).FirstOrDefault(t => RxApolice.IsMatch(t) && Dinheiro(t) is null && Documento(t) is null);
        if (valores.Count == 0 || apolice is null) return null;
        var nome = string.Join(" ", l.Palavras.TakeWhile(p => !p.Texto.Any(char.IsDigit)).Select(p => p.Texto)).Trim();
        var doc = l.Palavras.Select(p => Documento(p.Texto)).FirstOrDefault(d => d is not null);
        return new LinhaExtratoLida(nome, doc, apolice, null, null, null, null,
            valores.Count >= 2 ? valores[0] : null, null, valores[^1]);
    }

    // ── Cabeçalho do extrato ──────────────────────────────────────────

    private static readonly Regex RxCnpj = new(@"\b\d{2}\.?\d{3}\.?\d{3}/?\d{4}-?\d{2}\b");
    private static readonly Regex RxData = new(@"\b(\d{2})/(\d{2})/(\d{4})\b");
    private static readonly Regex RxApolice = new(@"^[\dA-Z][\d.\-/]{5,}$");

    private static (string? Nome, string? Cnpj) Seguradora(List<Linha> linhas)
    {
        var cabecalho = linhas.Take(25).ToList();
        var nome = cabecalho.Select(l => l.Texto)
            .FirstOrDefault(t => Regex.IsMatch(SemAcento(t), @"\b(SEGURADORA|SEGUROS|CIA\.?|COMPANHIA|PREVIDENCIA|CAPITALIZACAO)\b", RegexOptions.IgnoreCase)
                                 && !Regex.IsMatch(SemAcento(t), @"CORRETORA|CORRETOR\b", RegexOptions.IgnoreCase));
        if (nome is not null) nome = RxCnpj.Replace(Regex.Replace(nome, @"(?i)\bCNPJ\b\s*:?", ""), "").Trim(' ', '-', ':', '|');

        // CNPJ: o da linha da seguradora; senão o primeiro do cabeçalho que não esteja numa linha de corretora.
        string? cnpj = null;
        foreach (var l in cabecalho)
        {
            if (RxCnpj.Match(l.Texto) is not { Success: true } m) continue;
            var corretora = Regex.IsMatch(SemAcento(l.Texto), "CORRETOR", RegexOptions.IgnoreCase);
            if (corretora) continue;
            cnpj = new string(m.Value.Where(char.IsDigit).ToArray());
            if (nome is not null && l.Texto.Contains(nome.Split(' ')[0], StringComparison.OrdinalIgnoreCase)) break;
            break;
        }
        return (string.IsNullOrWhiteSpace(nome) ? null : nome, cnpj);
    }

    private static (DateTime? De, DateTime? Ate) Periodo(List<Linha> linhas)
    {
        foreach (var l in linhas.Take(40))
        {
            var t = SemAcento(l.Texto);
            if (!Regex.IsMatch(t, @"(?i)periodo|referencia|competencia|de\s+\d{2}/\d{2}/\d{4}\s+(a|ate)")) continue;
            var datas = RxData.Matches(l.Texto).Select(m => Data(m)).Where(d => d is not null).ToList();
            if (datas.Count >= 2) return (datas[0], datas[1]);
            if (Regex.Match(t, @"(?i)(\d{2})/(\d{4})") is { Success: true } mm
                && DateTime.TryParseExact($"01/{mm.Groups[1].Value}/{mm.Groups[2].Value}", "dd/MM/yyyy", Br, DateTimeStyles.None, out var ini))
                return (ini, ini.AddMonths(1).AddDays(-1));
        }
        return (null, null);
    }

    private static DateTime? DataExtrato(List<Linha> linhas)
    {
        foreach (var l in linhas.Take(40))
            if (Regex.IsMatch(SemAcento(l.Texto), @"(?i)\b(data|emissao|emitido|gerado)\b") && RxData.Match(l.Texto) is { Success: true } m
                && !Regex.IsMatch(SemAcento(l.Texto), @"(?i)periodo"))
                return Data(m);
        return null;
    }

    private static string? NumeroExtrato(List<Linha> linhas)
    {
        foreach (var l in linhas.Take(40))
            if (Regex.Match(SemAcento(l.Texto), @"(?i)\b(extrato|demonstrativo|lote)\s*(n[o.ºª°]?|numero|num\.?)\s*:?\s*([A-Z0-9][\w\-/.]*)") is { Success: true } m
                && m.Groups[3].Value.Any(char.IsDigit))
                return m.Groups[3].Value;
        return null;
    }

    private static DateTime? Data(Match m) =>
        DateTime.TryParseExact(m.Value, "dd/MM/yyyy", Br, DateTimeStyles.None, out var d) ? d : null;

    private static bool EhTotal(Linha l)
    {
        var t = SemAcento(l.Texto).ToUpperInvariant();
        return Regex.IsMatch(t, @"^\s*(TOTAL|TOTAIS|SUBTOTAL|VALOR TOTAL)\b") || Regex.IsMatch(t, @"\bTOTAL (GERAL|DE COMISS|COMISS|BRUTO)");
    }

    /// <summary>Total impresso: o valor na coluna de comissão; sem colunas, o primeiro valor da linha de total.</summary>
    private static decimal? ValorTotal(Linha l, Colunas? colunas)
    {
        if (colunas?.Comissao is { } c && colunas.Valor(l, c) is { } v) return v;
        var valores = l.Palavras.Select(p => Dinheiro(p.Texto)).Where(x => x is not null).ToList();
        return valores.Count == 0 ? null : valores.Count == 1 ? valores[0] : valores[^1];
    }

    // ── Colunas da tabela ─────────────────────────────────────────────

    internal enum Campo { Segurado, Documento, Apolice, Endosso, Proposta, Parcela, Ramo, Premio, Percentual, Comissao, Outro }

    /// <summary>Mapa coluna → posição horizontal, montado a partir da linha de títulos.</summary>
    internal sealed class Colunas
    {
        private readonly List<(Campo Campo, double Centro, double Esq, double Dir)> _cols;
        private Colunas(List<(Campo, double, double, double)> cols) => _cols = cols;

        public Campo? Comissao => _cols.Any(c => c.Campo == Campo.Comissao) ? Campo.Comissao : null;

        /// <summary>Reconhece a linha de títulos: precisa de uma coluna de comissão e de apólice ou segurado.</summary>
        public static Colunas? Detectar(Linha l)
        {
            var cols = new List<(Campo, double, double, double)>();
            foreach (var grupo in Agrupar(l.Palavras))
            {
                var campo = Classificar(grupo.Texto);
                if (campo is null) continue;
                // Títulos de duas palavras do mesmo campo ("Valor Comissão") viram um só.
                if (cols.Count > 0 && cols[^1].Item1 == campo && campo != Campo.Outro) continue;
                cols.Add((campo.Value, (grupo.Esq + grupo.Dir) / 2, grupo.Esq, grupo.Dir));
            }
            var temComissao = cols.Any(c => c.Item1 == Campo.Comissao);
            var temChave = cols.Any(c => c.Item1 is Campo.Apolice or Campo.Segurado);
            if (!temComissao || !temChave || cols.Count(c => c.Item1 != Campo.Outro) < 3) return null;

            // Se houver mais de uma coluna de comissão (bruta, IR, líquida), fica a primeira não líquida.
            return new Colunas(cols);
        }

        private static IEnumerable<(string Texto, double Esq, double Dir)> Agrupar(IReadOnlyList<Palavra> palavras)
        {
            // Palavras de um mesmo título ficam próximas (espaço simples); colunas têm vão maior.
            var atual = new List<Palavra>();
            foreach (var p in palavras)
            {
                if (atual.Count > 0 && p.Esq - atual[^1].Dir > Math.Max(4, atual[^1].Altura * 0.9))
                {
                    yield return (string.Join(" ", atual.Select(a => a.Texto)), atual[0].Esq, atual[^1].Dir);
                    atual.Clear();
                }
                atual.Add(p);
            }
            if (atual.Count > 0) yield return (string.Join(" ", atual.Select(a => a.Texto)), atual[0].Esq, atual[^1].Dir);
        }

        internal static Campo? Classificar(string titulo)
        {
            var t = SemAcento(titulo).ToUpperInvariant().Trim();
            if (t.Length == 0) return null;
            if (Regex.IsMatch(t, @"LIQUID|IRRF|\bIR\b|\bISS\b|IMPOSTO|DESCONTO|ESTORNO\b")) return Campo.Outro;
            if (Regex.IsMatch(t, @"COMISS|COMIS\.|VL\.? ?COM|VALOR COM")) return Campo.Comissao;
            if (t is "%" || Regex.IsMatch(t, @"^%|PERC|TAXA|ALIQ|% COM")) return Campo.Percentual;
            if (Regex.IsMatch(t, @"PREMIO|PREM\.|BASE")) return Campo.Premio;
            if (Regex.IsMatch(t, @"APOLICE|APOL\.?|CONTRATO|CERTIFICADO")) return Campo.Apolice;
            if (Regex.IsMatch(t, @"ENDOSSO|^END\.?$")) return Campo.Endosso;
            if (Regex.IsMatch(t, @"PROPOSTA|^PROP\.?$")) return Campo.Proposta;
            if (Regex.IsMatch(t, @"PARCELA|^PARC\.?$|^PARC\b")) return Campo.Parcela;
            if (Regex.IsMatch(t, @"\bRAMO\b|PRODUTO")) return Campo.Ramo;
            if (Regex.IsMatch(t, @"CPF|CNPJ|DOCUMENTO")) return Campo.Documento;
            if (Regex.IsMatch(t, @"SEGURADO|CLIENTE|\bNOME\b|ESTIPULANTE|TOMADOR")) return Campo.Segurado;
            return Campo.Outro;
        }

        /// <summary>
        /// Cada coluna vai do início do seu título até o início do título seguinte: cobre texto alinhado à esquerda
        /// e números alinhados à direita da mesma coluna. A palavra cai na coluna onde está o seu centro.
        /// </summary>
        private int Indice(Palavra p)
        {
            var centro = (p.Esq + p.Dir) / 2;
            var indice = 0;
            for (var i = 0; i < _cols.Count; i++)
                if (_cols[i].Esq - 3 <= centro) indice = i;
            return indice;
        }

        private Dictionary<int, string> Distribuir(Linha l)
        {
            var celulas = new Dictionary<int, List<string>>();
            foreach (var p in l.Palavras)
            {
                var i = Indice(p);
                if (!celulas.TryGetValue(i, out var lista)) celulas[i] = lista = [];
                lista.Add(p.Texto);
            }
            return celulas.ToDictionary(k => k.Key, k => string.Join(" ", k.Value));
        }

        private string? Celula(Dictionary<int, string> cel, Campo campo)
        {
            var i = _cols.FindIndex(c => c.Campo == campo);
            return i >= 0 && cel.TryGetValue(i, out var v) ? v.Trim() : null;
        }

        public decimal? Valor(Linha l, Campo campo) => Dinheiro(Celula(Distribuir(l), campo));

        public LinhaExtratoLida? Ler(Linha l)
        {
            var cel = Distribuir(l);
            var comissao = Dinheiro(Celula(cel, Campo.Comissao));
            if (comissao is null) return null;
            var segurado = Celula(cel, Campo.Segurado);
            var apolice = Celula(cel, Campo.Apolice);
            if (string.IsNullOrWhiteSpace(segurado) && string.IsNullOrWhiteSpace(apolice)) return null;

            var docTexto = Celula(cel, Campo.Documento);
            var documento = Documento(docTexto) ?? Documento(segurado);
            if (segurado is not null && documento is not null) segurado = RxDoc.Replace(segurado, "").Trim(' ', '-');
            var perc = Celula(cel, Campo.Percentual);
            return new LinhaExtratoLida(
                segurado ?? "", documento, Vazio(apolice), Vazio(Celula(cel, Campo.Endosso)), Vazio(Celula(cel, Campo.Proposta)),
                Vazio(Celula(cel, Campo.Parcela)), Vazio(Celula(cel, Campo.Ramo)),
                Dinheiro(Celula(cel, Campo.Premio)), Percentual(perc), decimal.Round(comissao.Value, 2));
        }

        /// <summary>Texto que caiu só na coluna do segurado (nome quebrado em duas linhas).</summary>
        public string? SoTextoNoSegurado(Linha l)
        {
            var cel = Distribuir(l);
            var iSeg = _cols.FindIndex(c => c.Campo == Campo.Segurado);
            if (iSeg < 0 || cel.Count != 1 || !cel.ContainsKey(iSeg)) return null;
            var t = cel[iSeg];
            return t.Any(char.IsDigit) ? null : t;
        }
    }

    // ── Números ───────────────────────────────────────────────────────

    private static readonly Regex RxDinheiro = new(@"^(?<neg1>-)?\(?(?:R\$)?\s*(?<num>\d{1,3}(?:\.\d{3})*,\d{2}|\d+,\d{2})\)?(?<neg2>-|\s?D)?$");
    private static readonly Regex RxDoc = new(@"\b\d{3}\.?\d{3}\.?\d{3}-?\d{2}\b|\b\d{2}\.?\d{3}\.?\d{3}/?\d{4}-?\d{2}\b");

    /// <summary>Valor em reais (1.234,56; -1.234,56; (1.234,56); 1.234,56-). Null se não for valor.</summary>
    public static decimal? Dinheiro(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        var t = texto.Replace("R$", "").Trim();
        // Célula com mais de um token: usa o último que for valor.
        if (t.Contains(' '))
            return t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Dinheiro).LastOrDefault(v => v is not null);
        var m = RxDinheiro.Match(t);
        if (!m.Success) return null;
        var v = decimal.Parse(m.Groups["num"].Value, NumberStyles.Number, Br);
        var negativo = m.Groups["neg1"].Success || m.Groups["neg2"].Success || (t.StartsWith('(') && t.EndsWith(')'));
        return negativo ? -v : v;
    }

    private static decimal? Percentual(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        var t = texto.Replace("%", "").Trim();
        return decimal.TryParse(t, NumberStyles.Number, Br, out var d) && d is >= 0 and <= 100 ? d : null;
    }

    private static string? Documento(string? texto)
    {
        if (texto is null || RxDoc.Match(texto) is not { Success: true } m) return null;
        var d = new string(m.Value.Where(char.IsDigit).ToArray());
        return d.Length is 11 or 14 ? d : null;
    }

    private static string? Vazio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string SemAcento(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }

    // ── Texto do PDF em linhas ────────────────────────────────────────

    internal sealed record Palavra(string Texto, double Esq, double Dir, double Base, double Altura);

    internal sealed record Linha(IReadOnlyList<Palavra> Palavras)
    {
        public string Texto { get; } = string.Join(" ", Palavras.Select(p => p.Texto));
    }

    /// <summary>Agrupa as palavras da página em linhas pela altura (tolerância de meia letra), da esquerda para a direita.</summary>
    internal static List<Linha> Linhas(Page pagina) =>
        Agrupar(pagina.GetWords()
            .Where(w => !string.IsNullOrWhiteSpace(w.Text))
            .Select(w => new Palavra(w.Text.Trim(), w.BoundingBox.Left, w.BoundingBox.Right, w.BoundingBox.Bottom,
                Math.Max(1, w.BoundingBox.Height))));

    internal static List<Linha> Agrupar(IEnumerable<Palavra> palavras)
    {
        var linhas = new List<List<Palavra>>();
        foreach (var p in palavras.OrderByDescending(p => p.Base))
        {
            var alvo = linhas.FirstOrDefault(l => Math.Abs(l[0].Base - p.Base) <= Math.Max(2, p.Altura * 0.5));
            if (alvo is null) linhas.Add([p]);
            else alvo.Add(p);
        }
        return linhas.Select(l => new Linha(l.OrderBy(p => p.Esq).ToList())).ToList();
    }
}

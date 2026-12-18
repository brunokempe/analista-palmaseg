using System.Diagnostics;
using System.IO;
using System.Windows;
using AnalistaPalmaseg.App.Views;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.App.ViewModels;

/// <summary>Ações sobre uma NFS-e usadas por mais de uma tela (Emitir nota, Notas, Visão geral).</summary>
public static class NotaAcoes
{
    public static async Task AbrirDanfseAsync(NotaFiscalService service, NotaFiscalServico nota)
    {
        var pdf = await service.ObterDanfseAsync(nota.Id);
        var caminho = Path.Combine(Path.GetTempPath(), $"DANFSe-{nota.ChaveAcesso ?? nota.Id.ToString()}.pdf");
        await File.WriteAllBytesAsync(caminho, pdf);
        Process.Start(new ProcessStartInfo(caminho) { UseShellExecute = true });
    }

    /// <param name="qual">"dps" para a DPS enviada; qualquer outro valor para o XML da NFS-e autorizada.</param>
    public static async Task SalvarXmlAsync(NotaFiscalService service, NotaFiscalServico nota, string? qual)
    {
        var (dps, nfse) = await service.ObterXmlsAsync(nota.Id);
        var xml = qual == "dps" ? dps : nfse;
        if (xml is null)
        {
            Aviso("XML ainda não disponível para esta nota.");
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = qual == "dps" ? $"DPS-{nota.SerieDps}-{nota.NumeroDps}.xml" : $"NFSe-{nota.ChaveAcesso}.xml",
            Filter = "XML (*.xml)|*.xml",
        };
        if (dlg.ShowDialog() == true) await File.WriteAllTextAsync(dlg.FileName, xml);
    }

    public static void ConsultaPublica(NotaFiscalServico nota)
    {
        if (nota.ChaveAcesso is { } chave)
            Process.Start(new ProcessStartInfo(SefinClient.UrlConsultaPublica(chave, nota.Ambiente)) { UseShellExecute = true });
    }

    public static void CopiarChave(NotaFiscalServico nota)
    {
        if (nota.ChaveAcesso is { } chave) Clipboard.SetText(chave);
    }

    /// <summary>Pede o motivo e registra o cancelamento. Retorna true se a Sefin registrou.</summary>
    public static async Task<bool> CancelarAsync(NotaFiscalService service, NotaFiscalServico nota, string? usuario)
    {
        var dlg = new MotivoNfseDialog("Cancelar NFS-e",
            $"Cancelar a NFS-e {nota.NumeroNfse} de {nota.Tomador?.Nome} ({nota.ValorServico:C2})? " +
            "O cancelamento é registrado na Sefin e não pode ser desfeito.",
            [
                new("1", "1 · Erro na emissão"),
                new("2", "2 · Serviço não prestado"),
                new("9", "9 · Outros"),
            ], "Cancelar nota", descricaoObrigatoria: true)
        { Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true) return false;

        var ev = await service.CancelarAsync(nota.Id, dlg.Codigo, dlg.Motivo, usuario);
        if (ev.Status == StatusEventoNfse.Registrado)
        {
            MessageBox.Show("Cancelamento registrado.", "NFS-e", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }
        var explicacao = MensagensSefin.Explicar(ev.CodigoErro, ev.MensagemErro);
        Aviso($"Cancelamento não registrado: {explicacao.Mensagem}" + (explicacao.Dica is null ? "" : $"\n\n{explicacao.Dica}"));
        return false;
    }

    /// <summary>Pede o motivo da substituição. Null se o usuário desistiu.</summary>
    /// <summary>Pede data/valor e marca a nota como recebida. True se marcou.</summary>
    public static async Task<bool> MarcarRecebidaAsync(RecebimentoNfseService service, NotaFiscalServico nota, string? usuario)
    {
        var dlg = new Views.RecebimentoNfseDialog(
            $"NFS-e {nota.NumeroNfse} de {nota.Tomador?.Nome}: líquido {Auditoria.Moeda(nota.ValorLiquido)}. Quando e quanto caiu na conta?",
            nota.ValorLiquido) { Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true) return false;
        await service.MarcarRecebidaAsync(nota.Id, dlg.Data, dlg.Valor, dlg.Observacao, usuario);
        return true;
    }

    public static (string Codigo, string Motivo)? PedirMotivoSubstituicao(NotaFiscalServico nota)
    {
        var dlg = new MotivoNfseDialog("Substituir NFS-e",
            $"A NFS-e {nota.NumeroNfse} será substituída por uma nova. Quando a nova for autorizada, a original fica como \"Substituída\".",
            [
                new("01", "01 · Desenquadramento do Simples Nacional"),
                new("02", "02 · Enquadramento no Simples Nacional"),
                new("03", "03 · Inclusão retroativa de imunidade/isenção"),
                new("04", "04 · Exclusão retroativa de imunidade/isenção"),
                new("05", "05 · Rejeição pelo tomador/intermediário"),
                new("99", "99 · Outros (descrever)"),
            ], "Continuar", descricaoObrigatoria: false)
        { Owner = Application.Current.MainWindow };
        return dlg.ShowDialog() == true ? (dlg.Codigo, dlg.Motivo) : null;
    }

    public static string TextoStatus(NotaFiscalServico n) => n.Status switch
    {
        StatusNota.NaFila when n.Tentativas > 0 => $"Na fila (tentativa {n.Tentativas + 1})",
        StatusNota.NaFila => "Na fila",
        StatusNota.Transmitindo => "Transmitindo",
        StatusNota.Autorizada => "Autorizada",
        StatusNota.Rejeitada => "Rejeitada",
        StatusNota.Erro => "Erro",
        StatusNota.Cancelada => "Cancelada",
        StatusNota.Substituida => "Substituída",
        _ => "Rascunho",
    };

    public static void Aviso(string msg) =>
        MessageBox.Show(msg, "Notas fiscais", MessageBoxButton.OK, MessageBoxImage.Warning);
}

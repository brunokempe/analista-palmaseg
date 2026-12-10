namespace AnalistaPalmaseg.Core.Models;

// Destaque das linhas na tela de Emissão (renovações Ren. Palma e seguros novos),
// para o emissor enxergar em que etapa cada contrato está.
public enum CorEmissao
{
    Nenhuma,   // emitido — tudo concluído, sem destaque
    Verde,     // ainda não enviado para assinatura
    Azul,      // enviado, aguardando o cliente assinar
    Amarelo,   // assinado (finalizado) e ainda não emitido
    Vermelho   // assinado, não emitido e a data de vigência já passou
}

public static class CorEmissaoHelper
{
    public static CorEmissao Calcular(bool enviadoAssinatura, bool assinaturaFeita, bool seguroEmitido, DateTime? vigencia)
    {
        if (seguroEmitido) return CorEmissao.Nenhuma;

        // Assinatura feita implica que foi enviada (registros antigos não têm o "enviado" marcado).
        if (assinaturaFeita)
            return vigencia.HasValue && vigencia.Value.Date < DateTime.Today
                ? CorEmissao.Vermelho
                : CorEmissao.Amarelo;

        return enviadoAssinatura ? CorEmissao.Azul : CorEmissao.Verde;
    }
}

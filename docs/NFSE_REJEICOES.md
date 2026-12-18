# Base de conhecimento de rejeições da NFS-e

Quando a Sefin rejeita uma nota, o gestor mostra a mensagem original e, logo abaixo, **a causa, como corrigir, onde corrigir e os casos anteriores** da mesma rejeição. Essas informações vêm da base de conhecimento:

`src/AnalistaPalmaseg.Core/Services/Nfse/BaseRejeicoes.json`

O arquivo vai embutido no gestor, então uma entrada nova só aparece para os usuários a partir da próxima versão publicada.

## Como o gestor escolhe a orientação

1. **Pelo código da rejeição** (ex.: `E0657`). Se ele não vier separado, o gestor procura o código no começo da mensagem. Se o código estiver na base, a orientação vem de lá.
2. **Por palavras-chave na mensagem**, quando o código ainda não está na base. A dica é genérica, só para ajudar a achar o campo (ver `MensagensSefin.cs`).
3. **Sem orientação**: aparece apenas a mensagem da Sefin. É sinal de que falta uma entrada na base.

## Quando surgir uma rejeição nova

1. Anote o código, a mensagem completa e o contexto: emissor, município, serviço, tomador e ambiente.
2. Descubra a causa. As fontes de consulta estão no fim deste documento.
3. Corrija e reenvie até a nota ser autorizada.
4. Acrescente a entrada em `BaseRejeicoes.json`. Se o código já existir, acrescente só um item em `casos`:

```json
{
  "codigo": "E0000",
  "titulo": "Frase curta do problema",
  "causa": "Por que a Sefin recusa, em linguagem de usuário.",
  "comoCorrigir": "O que fazer, passo a passo.",
  "onde": "Tela › campo onde se corrige",
  "casos": [
    {
      "data": "AAAA-MM-DD",
      "ambiente": "homologacao | producao",
      "contexto": "Emissor, município, serviço, tomador, valor relevante.",
      "solucao": "O que foi feito e o resultado (ex.: autorizada, NFS-e nº X)."
    }
  ]
}
```

5. Rode os testes (`dotnet test tests/AnalistaPalmaseg.Core.Tests`). O teste `Base_de_rejeicoes_e_valida` confere se o JSON está bem formado, se os códigos não se repetem e se os campos obrigatórios estão preenchidos.

Escreva `causa` e `comoCorrigir` para quem usa o gestor, não para o desenvolvedor. Quando a correção for no próprio gestor (leiaute, regra de montagem da DPS), diga isso claramente, como na `E1235`.

## Rejeições já registradas

| Código | Problema | Correção em uma linha |
|---|---|---|
| E1235 | Falha no esquema XML da DPS | Campo fora do leiaute; se for `versao` ou campo novo, atualizar o gestor |
| E0120 | IM do prestador não deve ser informada | Apagar a inscrição municipal do emissor |
| E0237 | Endereço do tomador obrigatório com ISS retido | Completar o endereço do tomador (o gestor já barra antes de enviar) |
| E0657 | Retenção do ISS em desacordo com o município | Inverter "ISS retido pelo tomador" |

Ao acrescentar uma entrada no JSON, atualize esta tabela.

## Fontes de consulta

- Mensagens e regras de validação da DPS: Anexo I (SEFIN/ADN DPS-NFS-e) em gov.br/nfse › Documentação técnica.
- Esquemas XSD vigentes: em homologação, ficam na página de Produção restrita da documentação técnica. Uma cópia está em `src/AnalistaPalmaseg.Core/Schemas/Nfse/<versão>`.
- DANFSe: NT 008 SE/CGNFS-e (v1.03).
- Regras de retenção, alíquota e convênio do município: definidas pela prefeitura na Sefin. Confirmar com o contador ou com a prefeitura.

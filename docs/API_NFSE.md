# API de NFS-e do gestor

Para sistemas de terceiros (seguradoras, ERPs, o site da corretora) emitirem e consultarem NFS-e de **um CNPJ**
cadastrado no gestor. A especificação completa (OpenAPI 3) fica em `GET /openapi/v1.json` no próprio servidor.

## Subir o servidor

Projeto `src/AnalistaPalmaseg.Api` (ASP.NET Core, .NET 10). Usa o **mesmo banco** do gestor; não aplica migrações
(quem migra é o aplicativo do gestor ao abrir).

| Variável | O quê |
|---|---|
| `ConnectionStrings__Default` | Connection string do PostgreSQL do gestor |
| `Nfse__ChaveMestra` | A mesma chave mestra do gestor (abre o certificado A1 e os segredos dos webhooks) |
| `Nfse__ProcessarFila` | `true` para este servidor também transmitir a fila à Sefin e enviar os webhooks |
| `Api__RequisicoesPorMinuto` | Limite por chave (padrão 120) |

```powershell
$env:ConnectionStrings__Default = "Host=...;Database=...;Username=...;Password=..."
$env:Nfse__ChaveMestra = "..."
dotnet run --project src/AnalistaPalmaseg.Api
```

Publique atrás de HTTPS (proxy reverso). A fila pode rodar aqui e nas estações ao mesmo tempo: cada nota e cada
aviso é reservado com `FOR UPDATE SKIP LOCKED`, então nada é enviado duas vezes.

## Chaves

Criadas em **Notas fiscais › Configuração › Integrações**, uma por integrador e por CNPJ. O texto completo
(`nfse_{prefixo}_{segredo}`) aparece **só na criação**; o banco guarda apenas o SHA-256. Por padrão a chave emite e
consulta; cancelar é opcional. Revogar corta o acesso na hora.

```
Authorization: Bearer nfse_3f9a1c2b7d10_...
```

## Emitir

```http
POST /v1/notas
Content-Type: application/json

{
  "referencia": "PED-2026-000123",
  "tomador": { "documento": "52998224725", "nome": "FULANO DE TESTE", "email": "fulano@exemplo.com" },
  "valor": 215.96,
  "descricao": "Comissão apólice 15266014",
  "competencia": "2026-12-01",
  "servicoId": 3
}
```

- `202` — aceita, nota `na_fila`. A transmissão é assíncrona.
- `200` — o mesmo pedido (mesma `referencia` e mesmos dados) já existia: devolve a mesma nota, sem duplicar.
- `409` — a `referencia` já foi usada com dados diferentes.
- `422` — recusado (tomador inválido, emissão bloqueada pelo checklist, alíquota do mês não informada...). Pode
  reenviar com a mesma `referencia` depois de corrigir.

`servicoId` só é obrigatório quando o CNPJ tem mais de um serviço ativo (`GET /v1/emissor` lista). `competencia`
padrão: hoje. O ISS e os tributos são calculados pela alíquota do mês cadastrada no gestor.

Consultas: `GET /v1/notas/{id}`, `GET /v1/notas?referencia=...`, `GET /v1/notas?situacao=autorizada&desde=2026-12-01`,
`GET /v1/notas/{id}/xml`, `GET /v1/notas/{id}/danfse`. Cancelar: `POST /v1/notas/{id}/cancelamento`
com `{"codigo":"1","motivo":"..."}`.

Situações: `na_fila`, `transmitindo`, `autorizada`, `rejeitada`, `erro`, `cancelada`, `substituida`.

## Webhooks

Cadastrados na mesma tela (URL https, CNPJ ou todos, eventos). Eventos: `nota.autorizada`, `nota.rejeitada`,
`nota.cancelada`, `nota.substituida` (e `teste`, pelo botão da tela).

```http
POST {sua URL}
X-Nfse-Evento: nota.autorizada
X-Nfse-Evento-Id: 5b0c...
X-Nfse-Assinatura: t=1797600000,v1=9f86d0...

{ "id": "5b0c...", "evento": "nota.autorizada", "ocorridoEm": "...", "nota": { ...mesmo formato do GET /v1/notas/{id}... } }
```

Responda **2xx em até 15 s**. Sem isso, novas tentativas em 1 min, 5 min, 15 min, 1 h, 3 h, 6 h e 12 h (8 no total);
depois fica "Falhou" na tela, de onde dá para reenviar. Uma retentativa manda o **mesmo** evento (mesmo `id`): use-o
para ignorar repetições. A ordem não é garantida; compare `ocorridoEm` ou consulte a nota.

### Conferir a assinatura

`v1 = hex(HMAC-SHA256(segredo, t + "." + corpo))`, com o corpo **exatamente** como chegou. Recuse se `t` estiver a mais
de 5 minutos do seu relógio.

```csharp
// C# — o gestor tem a mesma função: AssinaturaWebhook.Verificar(segredo, corpo, cabecalho, DateTimeOffset.Now)
var partes = cabecalho.Split(',').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
var hmac = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(segredo),
    Encoding.UTF8.GetBytes($"{partes["t"]}.{corpo}"))).ToLowerInvariant();
var ok = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hmac), Encoding.ASCII.GetBytes(partes["v1"]))
         && Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - long.Parse(partes["t"])) <= 300;
```

```js
// Node.js
const crypto = require("crypto");
function verificar(segredo, corpo, cabecalho) {
  const p = Object.fromEntries(cabecalho.split(",").map(s => s.split("=", 2)));
  const esperado = crypto.createHmac("sha256", segredo).update(`${p.t}.${corpo}`).digest("hex");
  return crypto.timingSafeEqual(Buffer.from(esperado), Buffer.from(p.v1))
      && Math.abs(Date.now() / 1000 - Number(p.t)) <= 300;
}
```

## Conferência

**Integrações › Conferência** mostra cada pedido recebido → a nota gerada (situação, número) → se o aviso chegou ao
integrador. Destaca pedidos recusados, notas rejeitadas, avisos que falharam e valor do pedido diferente do da nota.

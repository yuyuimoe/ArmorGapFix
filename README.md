# ArmorGapFix

Plugin BepInEx/Harmony (cliente) para o SPT que corrige balas atravessando a armadura sem nem tocar na placa.

## O bug

Demonstrado por **Jbobyh** no vídeo [youtube.com/watch?v=1S7XiCr7bXE](https://www.youtube.com/watch?v=1S7XiCr7bXE). Crédito a ele pela descoberta.

Quando uma bala penetra ou fragmenta, o jogo cria um disparo "filho" cuja origem fica **2 mm à frente** do ponto de impacto. Nada dentro desse trecho é testado. Se a face de entrada de uma placa estiver ali, a placa é ignorada: o filho nasce já dentro dela, só encontra a face de saída, e saída não faz teste de armadura. O problema é esse deslocamento na penetração/fragmentação, não o ricochete.

Dois casos com o braço:

- **Saída:** a face frontal da placa fica menos de 2 mm depois da saída do braço (o braço nem precisa encostar na placa).
- **Entrada:** o braço atravessa a placa e a face dela fica menos de 2 mm depois da entrada no braço.

```mermaid
flowchart LR
    A[bala sai do braço] --> B{placa a menos de 2 mm?}
    B -- não --> C[placa é atingida normalmente]
    B -- "sim (jogo original)" --> D[filho nasce dentro da placa: armadura ignorada]
    B -- "sim (com o plugin)" --> C
```

## A correção

- **Salto por collider:** os 2 mm passam a valer só para os colliders que os disparos ancestrais atingiram ali; todo o resto é testado.
- **Recuo de 0,25 mm:** o primeiro segmento do filho é consultado a partir de 0,25 mm antes do ponto de contato, para não perder faces coincidentes.
- **Empate vai para a armadura:** superfícies a menos de 0,1 mm uma da outra contam como a mesma profundidade, e a placa vence.
- **Limite no tempo de voo:** um acerto atrás da origem do filho não pode gerar tempo restante maior que o passo (nem tempo de voo negativo).

A lógica de seleção está em `plugin/Core/HitSelector.cs`; os patches, em `plugin/Plugin.cs`.

## Compatibilidade

SPT **4.1.x**, testado **somente na 4.1.6**. Não funciona na 4.0 e não é para o EFT oficial.

## Instalação

Compile (abaixo) e copie `plugin/bin/Release/netstandard2.1/ArmorGapFix.dll` para `BepInEx/plugins/` da sua instalação do SPT.

## Configuração

Em `BepInEx/config/moe.yuyui.armorgapfix.cfg`, ambas aplicáveis durante a raid:

| Opção | Padrão | Efeito |
|---|---|---|
| `General/Enabled` | `true` | Liga a correção. |
| `General/Diagnostics` | `false` | Registra cada acerto em `BepInEx/ArmorGapFix.log` e compara com o jogo sem patch. Tem custo de desempenho. |

## Compilar e testar

Requer o .NET SDK (8 ou mais novo) e uma instalação do SPT 4.1.x, usada apenas para leitura das DLLs de referência.

```sh
export TARKOV_SPT_DIR="/caminho/para/o/SPT"   # pasta do jogo, a que contém BepInEx/
dotnet build plugin/ArmorGapFix.csproj -c Release
dotnet run --project plugin/tests -c Release
```

`TARKOV_SPT_DIR` pode ser trocado por `-p:SptDir=...` no `dotnet build`.

Os testes simulam caixas de colisão fora do jogo e rodam cada caso duas vezes: a lógica original **deve falhar** em alguns, e o `HitSelector` deve falhar em **0**.

## Verificação no jogo e seus limites

Teste A/B (plugin desligado/ligado) no SPT 4.1.6, com M855 disparada pelo `BallisticsCalculator` do jogo contra o rig do próprio personagem, usando placas classe 6 (Zhuk-6a). Os raios foram **escolhidos de propósito dentro da faixa do salto**. Sem desvio de trajetória após penetração, a face mirada da placa foi atingida:

| Caso (40 raios cada) | Desligado | Ligado |
|---|---|---|
| Saída do braço | 0/40 | 40/40 |
| Entrada no braço | 0/40 | 40/40 |
| Placa direta (controle) | 40/40 | 40/40 |

Esses números mostram que a faixa existe e é coberta. **Não** indicam a frequência do bug em partidas reais.

Não foi testado no jogo: alvo bot, disparo pelo gatilho, ricochete, fragmentos e geometria do mapa, custo por frame e multiplayer.

## FIKA

> Baseado **só em análise estática** do Fika.Core 2.4.6. Nunca foi executado em multiplayer.

- Não foram encontrados conflitos de patch.
- O plugin precisa estar na máquina que **calcula o disparo**: a do atirador (jogador → jogador e jogador → bot) e a do host/headless (bot → jogador e bot → bot). Instale em **todos**, inclusive no headless.
- Instalação parcial não causa erro nem dano duplicado; os disparos de quem não tem o plugin apenas continuam com o bug.
- Se `client.mods.required` ou `client.mods.optional` no `fika.jsonc` não estiverem vazios, adicione `moe.yuyui.armorgapfix`, senão os clientes são rejeitados. Todos precisam da **DLL idêntica**.
- A interação com o NarcoNet não foi verificada.
- O ponto de impacto pode ficar até cerca de 2,25 mm atrás da origem do disparo filho; o Fika não valida isso.

## Somente para desenvolvimento

- `plugin/harness/`: **nunca distribua nem instale para jogar.** Dispara balas no próprio jogador e zera o dano. Use só em uma cópia descartável do SPT. Compilação: `dotnet build plugin/harness/Harness.csproj -c Release`.
- `tools/ingame/`: scripts para acionar o harness pelo SPT AI Bridge em Linux/Proton. Variáveis: `SPT_TEST_DIR` (instalação de teste); `bridge.sh` também exige `WINEPREFIX` e `PROTONPATH`. O `spt-ai-bridge-local.patch` são ajustes locais aplicados ao código do SPT AI Bridge para esse ambiente.

# ArmorGapFix

[English](README.md) | **Português (Brasil)**

Plugin BepInEx/Harmony (cliente) para o SPT que corrige balas atravessando a armadura sem nem tocar na placa.

## O bug

Demonstrado por **Jbobyh** neste vídeo: [youtube.com/watch?v=1S7XiCr7bXE](https://www.youtube.com/watch?v=1S7XiCr7bXE). Crédito a ele pela descoberta.

Quando uma bala penetra ou fragmenta, o jogo cria um disparo "filho" cuja origem fica **2 mm à frente** do ponto de impacto. Nada dentro desse trecho é testado. Se a face de entrada de uma placa estiver ali, a placa é ignorada: o filho nasce já dentro dela, só encontra a face de saída, e saída não faz teste de armadura. O problema é esse deslocamento na penetração/fragmentação, não o ricochete.

Dois casos com o braço:

- **Saída:** a face frontal da placa fica menos de 2 mm depois do ponto onde a bala sai do braço (o braço nem precisa encostar na placa).
- **Entrada:** o braço atravessa a placa, e a face dela fica menos de 2 mm depois do ponto onde a bala entra no braço.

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

A lógica de seleção está em `Core/HitSelector.cs`; os patches, em `Core/Plugin.cs`.

## Compatibilidade

Use o zip que corresponde ao seu SPT; as duas DLLs não são intercambiáveis.

| SPT | ArmorGapFix | Zip | Testado em |
|---|---|---|---|
| 5.0.x (IL2CPP, BepInEx 6) | 1.0.0 | `yuyuimoe-ArmorGapFix-1.0.0-spt5.0.zip` | 5.0.1 |
| 4.1.x (Mono, BepInEx 5) | 1.0.0 | `ArmorGapFix-1.0.0.zip` | 4.1.6, 4.1.7 |

Não funciona na 4.0 e não é para o EFT oficial.

## Instalação

1. Feche o jogo.
2. Na [página de releases](https://github.com/yuyuimoe/ArmorGapFix/releases/tag/v1.0.0), baixe `yuyuimoe-ArmorGapFix-1.0.0-spt5.0.zip` para o SPT 5.0, ou `ArmorGapFix-1.0.0.zip` para o SPT 4.1.
3. Extraia na pasta do SPT (a que contém `BepInEx/`). O plugin fica em `BepInEx/plugins/ArmorGapFix.dll`.

Para desinstalar, apague `BepInEx/plugins/ArmorGapFix.dll` e `BepInEx/plugins/ArmorGapFix-licenses/`.

O plugin não tem dependências além do SPT e não faz conexões de rede.

## Configuração

Em `BepInEx/config/moe.yuyui.armorgapfix.cfg`; ambas podem ser alteradas durante a raid:

| Opção | Padrão | Efeito |
|---|---|---|
| `General/Enabled` | `true` | Liga a correção. |
| `General/Diagnostics` | `false` | Registra cada acerto em `BepInEx/ArmorGapFix.log` e compara com o jogo sem patch. Tem custo de desempenho. |

## Situação dos testes e limites

Todas as medições são testes A/B (plugin desligado/ligado) com M855 disparada pelo `BallisticsCalculator` do jogo contra o rig do próprio personagem, com placas classe 6. Os raios foram **escolhidos de propósito dentro da faixa do salto**: os números mostram que a faixa existe e é coberta, e **não** indicam a frequência do bug em partidas reais.

### SPT 5.0.1 (ArmorGapFix 1.0.0)

O bug continua no jogo: o disparo filho ainda começa 2 mm depois do ponto de impacto. Factory, sem bots. Com o desvio de trajetória após penetração desligado, acertos na face mirada da placa:

| Caso (40 raios cada) | Desligado | Ligado |
|---|---|---|
| Saída do braço | 0/40 | 40/40 |
| Entrada no braço | 0/40 | 40/40 |
| Placa direta (controle) | 40/40 | 40/40 |

Com o desvio normal do jogo a bala sai da linha mirada. Nesse caso, uma placa do tipo mirado registrou o tiro em 20 (saída) e 1 (entrada) de 40 raios com o plugin desligado, e em 40/40 ligado, nos dois casos.

Custo, em um microbenchmark de uma consulta de segmento (100.000 repetições, cerca de 11 µs cada), feito com uma compilação anterior deste port: nenhuma diferença mensurável de tempo entre desligado e ligado; com a correção ligada, cada consulta deixa cerca de 570–600 bytes no heap com coleta de lixo do IL2CPP (o interop empacota o retorno de cada chamada ao jogo), contra nenhum com ela desligada. O efeito no tempo de frame não foi medido.

O autor também experimentou uma compilação anterior deste port no jogo e relata que funcionou; foi um teste informal e nada foi registrado.

### SPT 4.1 (ArmorGapFix 1.0.0)

Mesmo A/B com placas Zhuk-6a no SPT 4.1.6, sem desvio: face mirada 0/40 desligado e 40/40 ligado na saída e na entrada do braço, 40/40 nos dois no controle. Repetido depois com o zip publicado no SPT 4.1.7: 0/40 desligado e 40/40 ligado na saída e na entrada do braço, 39/40 nos dois no controle. Uma matriz maior em clones (classes 3, 5 e 6; HP, M855 e M995) foi rodada na 4.1.6 (veja [a página no Forge](https://sp-mod.com/mod/3766/armor-gap-fix)). O autor também relata que funcionou em jogo cooperativo informal com um amigo; nada foi registrado.

### Não coberto

Alvo bot, disparo pelo gatilho, ricochete, fragmentos e geometria do mapa, tempo de frame, multiplayer. Na 5.0, também: outras classes de armadura e munições, e FIKA.

## FIKA

> Tudo aqui vem **só de análise estática**: Fika 3.0.0 com Fika Headless 2.0.0 no SPT 5.0, e Fika.Core 2.4.6 no SPT 4.1 (headless não analisado nesse). Fora o relato informal de cooperativo acima, que foi no SPT 4.1, nada foi verificado no jogo. **A versão para o SPT 5.0 não foi testada com FIKA.**

- Nenhum conflito de patch foi encontrado. O Fika Headless 2.0.0 modifica outra sobrecarga de `Shot.CheckCollision`, que chama a que o plugin modifica.
- O plugin precisa estar na máquina que **calcula o disparo**: a do atirador (jogador → jogador e jogador → bot) e a do host/headless (bot → jogador e bot → bot). Instale em **todas**, inclusive no headless.
- Instalação parcial não deve causar erro nem dano duplicado; os disparos calculados sem o plugin só continuam com o bug.
- Se `client.mods.required` ou `client.mods.optional` no `fika.jsonc` não estiverem vazios, adicione `moe.yuyui.armorgapfix`, senão os clientes são recusados. Todos precisam da **mesma DLL**; depois de atualizá-la, reinicie o servidor.
- A interação com o NarcoNet não foi verificada.
- O ponto de impacto pode ficar até cerca de 2,25 mm atrás da origem do disparo filho; o Fika não valida isso.

## Compilar e testar

Uma única árvore compila os dois plugins:

| Pasta | Conteúdo |
|---|---|
| `Core/` | O plugin, compilado nas duas versões. Nunca pergunta para qual SPT está sendo compilado. |
| `SPT-41/`, `SPT-50/` | O que cada versão faz do seu jeito: ponto de entrada, `Platform.cs`, referências, harness de teste. |
| `build/Package.proj` | Compila as duas em Release e gera um zip por versão do SPT. |

O SPT 5.0 compila com pacotes de referência do NuGet, sem precisar de instalação. O SPT 4.1 precisa de uma, usada só para ler as DLLs: copie `Directory.Build.props.user.example` para `Directory.Build.props.user` e ajuste os caminhos. O .NET SDK precisa ser 10 ou mais novo.

```sh
dotnet msbuild build/Package.proj                        # os dois zips, em artifacts/package/
dotnet build SPT-50/Plugin -c Release                    # só a DLL da 5.0
dotnet run --project tests -c Release
```

A versão das duas compilações é o `ModVersion` em `Directory.Build.props`. Os testes não precisam de uma instalação do SPT. Eles simulam caixas de colisão fora do jogo e rodam cada caso duas vezes: a lógica original **deve falhar** em alguns, e o `HitSelector` deve falhar em **0**.

## Somente para desenvolvimento

- `SPT-50/Harness/` e `SPT-41/Harness/`: acionadores de teste dentro do jogo. **Nunca distribua nem instale para jogar.** Disparam balas no próprio jogador, bloqueiam o dano e sobrescrevem a durabilidade das armaduras. Use só em uma cópia descartável do SPT. Compilação: `dotnet build SPT-50/Harness -c Release` ou `dotnet build SPT-41/Harness -c Release` (o da 4.1 precisa da instalação).
  O da 4.1 também cria clones passivos do jogador, em raid, para você atirar neles com suas próprias armas: `F6` cria, `F7` remove, `F8` restaura, `F9` jogador imortal, `F10` clones imortais (os dois ligados por padrão), `F11` correção ligada/desligada, `F5` overlay. A vida e a durabilidade do último clone atingido são copiadas para o seu personagem, então a tela do `Tab` mostra aquele clone; remova os clones antes de sair da raid.
- `tools/ingame/`: scripts para acionar o harness pelo SPT AI Bridge ([SPTSlopBridge](https://github.com/CJ-SPT/SPTSlopBridge)) em Linux/Proton. `launch.sh` (4.1) e `launch50.sh` (5.0) sobem o servidor, o bridge e o cliente da instalação de teste. Variáveis: `SPT_TEST_DIR` (instalação de teste); os scripts de launch e o `bridge.sh` também exigem `WINEPREFIX` e `PROTONPATH`. O `launch50.sh` espera uma compilação IL2CPP do bridge na instalação de teste, que o repositório acima não fornece. O `spt-ai-bridge-local.patch` são ajustes locais aplicados ao código do bridge 4.1 para esse ambiente.

## Divulgação sobre IA

O código e a documentação do plugin foram escritos em grande parte com o auxílio de IA.

## Licença

Copyright (C) 2026 Yui ([yuyuimoe](https://github.com/yuyuimoe)).

ArmorGapFix é software livre sob a **GNU Lesser General Public License v3.0 apenas** (`LGPL-3.0-only`): veja [COPYING.LESSER](COPYING.LESSER) e [COPYING](COPYING). Não há nenhuma garantia.

`tools/ingame/spt-ai-bridge-local.patch` modifica o SPTSlopBridge, que tem licença MIT (Copyright (c) 2026 cj): as linhas de contexto e as removidas continuam sob [essa licença MIT](https://github.com/CJ-SPT/SPTSlopBridge/blob/main/LICENSE).

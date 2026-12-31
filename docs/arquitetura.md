# Arquitetura

[← Voltar ao início](../README.md)

O código da versão atual fica em [`versoes/v1.0`](../versoes/v1.0): C#, .NET 10 e WPF.

## Os processos

Todos são o mesmo `.exe`, aberto de jeitos diferentes:

| Processo | Como abre | Administrador |
|---|---|---|
| Janela e ícone | Sem argumentos, ou com `--bandeja` (`--recolhido`: no lugar da cópia que tinha a janela) | Não |
| Agente | `--agente`, pela tarefa agendada | Sim |
| Estilo Mac (barra, widgets) | `--aparencia` | Não |
| Vigia da barra | `--aparencia --vigia` | Não |
| Vídeo do papel de parede | `--aparencia --papel` | Não |

- A janela fala com o agente por um canal do Windows, com uma lista fechada de pedidos (`AgentPolicy`).
- A janela publica o que mede no [canal de estado](../versoes/v1.0/CANAL-DE-ESTADO.md), e a barra só lê.
- A barra continua aberta se a janela fechar. Numa atualização, ela fecha antes e a versão nova a reabre.

## Os projetos

| Pasta | O que tem |
|---|---|
| `src/PerfilCerto` | O aplicativo: abertura (`App.xaml.cs`), janela (`UI/`), ícone (`Tray/`) e agente (`AgentMode.cs`) |
| `src/PerfilCerto.Core/Core` | As regras, uma pasta por assunto (veja abaixo) |
| `src/PerfilCerto.Core/Core/Agent` | A conversa entre a janela e o agente |
| `src/PerfilCerto.Core/Hardware` | O contato com o Windows, a BIOS da ASUS e o driver da NVIDIA |
| `src/PerfilCerto.Aparencia` | A barra do Mac (MacShell), o dock, os widgets e o papel animado |
| `tests/PerfilCerto.Tests` | Os testes, que não precisam do notebook |

### As pastas de `Core/Core`

| Pasta | Assunto |
|---|---|
| `Profiles` | Perfis, metas, ventoinhas e a trava por modelo |
| `Power` | Bateria, troca na tomada e o cuidado ao dormir |
| `Gpu` | Placa NVIDIA: modo Eco e placa travada |
| `Optimization` | Busca de clock da placa e curva da CPU |
| `Benchmark` | Teste 3D e pontuação |
| `Diagnostics` | Diagnóstico, travadas da janela e relatório para enviar |
| `Drivers` | Procura e instalação de drivers |
| `Game` | Tela do jogo e contagem de quadros |
| `Sensors` | Leitura dos sensores e canal de estado |
| `MacShell` | Liga, desliga e configura o Estilo Mac |
| `Storage` | Configuração, arquivos, registro (log) e relatórios |
| `Program` | Atualização, volta ao ícone, DLLs do WPF e catálogo de Recursos |
| `Agent` | A conversa entre a janela e o agente |

As pastas só organizam: os nomes no código (`PerfilCerto.Core`) são os mesmos em todas, menos em `Agent`.

### Por onde começar

| Arquivo, em `src/PerfilCerto.Core` | O que faz |
|---|---|
| `Core/Profiles/ProfileService.cs` | Escolhe e aplica os perfis |
| `Core/Profiles/Fans.cs` e `Core/Gpu/GpuEco.cs` | Regras das ventoinhas e do modo Eco |
| `Core/Gpu/StuckGpu.cs` | Placa NVIDIA travada: quando avisar e quando hibernar ao fechar a tampa |
| `Core/Power/SleepGuard.cs` | Não desligar nem religar a placa com o notebook para dormir |
| `Hardware/Hibernation.cs` | Hibernar e ler o que o Windows faz ao fechar a tampa |
| `Hardware/ExternalScreen.cs` | Saber se há um monitor externo em uso |
| `Core/Profiles/TestedModel.cs` | A trava por modelo |
| `Core/Storage/Config.cs` | O `config.json`. Grava só o que mudou; arquivo estragado vira uma cópia `.ruim-DATA` |
| `Core/Sensors/SensorPace.cs` | De quanto em quanto tempo os sensores são lidos |
| `Core/Sensors/StatusFeed.cs` | O canal de estado |
| `Core/MacShell/MacShellHost.cs` | Liga, desliga e reabre a barra |
| `Core/Diagnostics/FreezeWatch.cs` | Mede as travadas da janela |
| `Hardware/AsusAcpi.cs` | BIOS da ASUS: modos, sensores, ventoinhas e modo Eco |
| `Hardware/Nvml.cs` | Driver da NVIDIA: sensores e clocks |
| `Hardware/PowerPlans.cs` | Planos de energia do Windows |
| `Hardware/CpuSensors.cs` | Uso, clock e consumo da CPU |
| `Hardware/NvidiaDevice.cs` | Reinicia a placa que voltou do Eco sem responder |
| `Hardware/RestorePoint.cs` | Ponto de restauração antes dos drivers |
| `Hardware/ProtectedFile.cs` | Conserta a permissão do `.exe` |

Na `PerfilCerto.Aparencia`, as pastas são `Inicio` (abertura, vigia e processo do vídeo), `Config`, `Dados`,
`Sistema` (chamadas do Windows) e `Interface` (barra, dock, widgets, menus e busca).

## Compilar

Com o SDK do .NET 10 instalado, dentro de `versoes/v1.0`:

```powershell
dotnet test tests/PerfilCerto.Tests
```

```powershell
dotnet publish src/PerfilCerto -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

O `.exe` não é comprimido de propósito. Comprimido, cada processo descompacta o .NET na própria memória:
181 MB de memória privada em vez de 117 (medido em 24/12/2026, só com a janela).

## Publicar uma versão

O GitHub Actions ([exe-v1.yml](../.github/workflows/exe-v1.yml)) cuida disso:

1. A cada envio que muda o código da v1.0, ele roda os testes, gera o `.exe` e o abre como agente.
2. Se o envio foi para a `main`, publica em Releases com o número que está no `PerfilCerto.csproj`.
3. Mudança só em documentação (`.md`) não gera versão.

Por isso, toda mudança de código que vai para a `main` precisa de um número de versão novo. Sem ele, o
`.exe` da versão já publicada seria trocado.

Antes de mudar o código, leia os [princípios](../versoes/v1.0/PRINCIPIOS.md).

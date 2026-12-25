# PerfilCerto 1.0 (prévia em C#)

> [!WARNING]
> **Testado só no ASUS TUF Gaming F16 (FX608JHR).** Em outro notebook ASUS ficam liberados só os
> perfis de fábrica da ASUS (modo da ASUS + plano Equilibrado do Windows) e o limite de carga da
> bateria. Em outras marcas o PerfilCerto só lê sensores e roda o diagnóstico. Ventoinhas, modo Eco,
> clocks da placa, otimização e pontuação só no modelo testado (aviso no topo da janela). Versão de
> teste, sem garantia: use por sua conta e risco.

Versão nativa do Windows: janela WPF, ícone na bandeja e um `.exe` só,
sem Python e sem navegador. Usa a **mesma pasta de dados** da versão Python
(`%LOCALAPPDATA%\PerfilCerto`): perfis, otimização e relatórios continuam
valendo. As duas versões **não rodam ao mesmo tempo** (usam a mesma trava de
instância única, para não brigarem pelo hardware).

## O que esta prévia já faz

- Monitor: CPU (temperatura real da BIOS ASUS, uso, clock, consumo), GPU
  NVIDIA (temperatura, uso, clock, consumo), ventoinhas, RAM e memória de vídeo,
  com gráficos dos últimos 2 minutos. A temperatura fica laranja (CPU 85 °C, GPU 80 °C)
  e vermelha (CPU 95 °C, GPU 87 °C); é só aviso. Só lê os sensores com a janela aberta
  ou o MacShell ligado. Com a placa NVIDIA dormindo, não pergunta nada que a acorde: o clock
  aparece como "parada" e o consumo, como "—".
  Em outra aba, ou com a janela minimizada, lê a cada 4 s em vez de 1 s.
- Troca de perfil pelo botão do cabeçalho (de qualquer aba), pela aba Perfis e pelo ícone: Economia, Equilibrado,
  Desempenho e Manual; chave **Perfis do PerfilCerto × Perfis de fábrica
  (ASUS)**; modo Eco (placa dedicada desligada no Economia); curvas de
  ventoinha do Manual, nunca abaixo do Silencioso de fábrica.
- A troca fala direto com o Windows (API de planos de energia), com a BIOS
  da ASUS e com o driver da NVIDIA: nenhum programa é aberto no caminho.
- Atalhos: Ctrl+1 a Ctrl+9 abrem as abas, na ordem do menu. Com um teste
  rodando, as outras abas mostram um aviso com o andamento e o caminho de volta.
- Cartões de Perfis: pontos e consumo da última Pontuação 3D, modo da ASUS e
  placa dedicada; os ajustes ficam em "Detalhes técnicos". O Manual só aparece
  quando está configurado.
- Fechar ou minimizar a janela deixa o programa no ícone; "Sair" no menu do
  ícone encerra. Registro em `perfilcerto.log` (linhas marcadas com `v1`).
  Se a janela travar, a linha "Travada" diz se ela estava trabalhando ou
  esperando o Windows; a barra do Mac anota em `macshell.log` quanto demorou
  cada passo ao fechar.
  Um erro que se repete sai completo uma vez e depois só contado.
- Otimização da GPU: o mesmo teste CUDA (kernels PTX idênticos) da
  versão Python, com busca em duas etapas: clock de fábrica, núcleo de 30 em
  30 MHz até +300 e memória de 100 em 100 até +1000; na primeira falha, refina
  entre o último aprovado e o reprovado com passos que caem pela metade até o
  passo fino (núcleo 15 MHz, o menor degrau das NVIDIA; memória 50 e 25 MHz).
  Margem de 2 passos finos (1 se parou no teto sem falhar), e a memória nunca
  passa do ponto de maior banda (acima dele ela já corrige erros), confirmação longa
  (recuando um passo fino por vez se falhar) e varredura de eficiência em 7 limites de clock para o Economia e o
  Equilibrado. Retoma de onde parou depois de um travamento (`checkpoint.json`
  compartilhado). Depois, a curva da CPU (modo Equilibrado x Silencioso da
  ASUS, com conferência da GPU) decide o modo do Equilibrado, e a CPU é
  validada em carga no perfil Desempenho. O botão "Só a curva da CPU" refaz
  só essa parte (uns 3 a 8 min).
- Curvas de ventoinha próprias no Equilibrado (feitas a partir do teste de
  estresse: no Silencioso de fábrica a placa chegava a 87 °C e perdia 14% de
  desempenho): até ~70 °C ficam no nível do Silencioso; de 73 a 85 °C sobem
  mais forte (placa: 52% em 73 °C, 82% em 81 °C, 95% em 85 °C), sempre acima
  da curva de fábrica do Silencioso e abaixo da do Turbo. Regravadas ao acordar
  e ao ligar ou desligar a tomada (a BIOS pode voltar às de fábrica).
- Pontuação 3D, no estilo do 3DMark Time Spy: cena própria em
  Direct3D 11 a 2560x1440, fora da tela, com até 3 quadros na fila (como num
  jogo). Por perfil: aquecimento que não conta, teste gráfico 1 (geometria:
  131 mil cubos, 16 luzes), teste gráfico 2 (sombreamento: ray marching com
  sombras, oclusão e reflexo) e teste de CPU. Pontos gráficos = 40 x média
  harmônica do FPS dos dois testes; final = média harmônica ponderada (85%
  gráficos, 15% CPU). A ordem alterna perfil do PerfilCerto e de fábrica; a
  completa faz ida e volta e mostra a margem de erro, e diferença menor que a
  margem (ou 2%) é empate técnico. Mostra também pontos por watt, clock e uso
  da GPU, e grava o monitoramento segundo a segundo no relatório. Depois de
  cada troca, espera 10 s e o notebook esfriar (GPU 60 °C, CPU 70 °C; no
  máximo 1 min na rápida e 2 min na completa). Para pelo calor só 2 °C antes
  do limite de desaceleração da NVIDIA (entre 87 e 95 °C); uma passada parada
  pelo calor fica de fora, com aviso.
  Antes dos testes pesados, com o notebook frio, cada perfil roda a tarefa
  leve: 60 FPS travados a 1280x720 na placa integrada e uma conta curta da CPU
  a cada 0,5 s (consumo, quadros no tempo e tempo de resposta).
  Notas por objetivo (0 a 100), cada perfil pelo que promete, e o de fábrica
  com o mesmo nome pelos mesmos critérios (cada critério comparado com o
  melhor valor da rodada):
  - Economia: mínimo = 60 FPS na tarefa leve (95% dos quadros) e resposta da
    CPU em até 33 ms (dois quadros a 60 Hz); consumo na tarefa leve 60%, consumo em carga
    20%, tempo de resposta 20%.
  - Equilibrado: mínimo = 85% da maior pontuação; eficiência 45%, pontuação
    35%, consumo na tarefa leve 10%, temperatura da placa 10%.
  - Desempenho: mínimo = nenhuma passada parada pelo calor; pontuação 65%,
    1% mais lentos 20%, folga de temperatura 15%.
  85 ou mais = atingiu, 65 a 84 = parcial, abaixo de 65 = abaixo.
  Teste de estresse: 20 loops de 15 s no perfil ativo; passa com o pior loop a
  97% ou mais do melhor, como o do 3DMark. A cada 2 s um quadro fixo é
  conferido pixel a pixel (artefato = clock instável). A mesma cena confirma o
  resultado da otimização da GPU antes de gravar os perfis.
- Diagnóstico: 26 verificações em uns 15 s, com 8 s de carga na CPU.
  Grava o relatório no mesmo formato da versão Python e o `capacidades.json`.
  Com a placa desligada no modo Eco, a parte da GPU não é testada e mantém o
  resultado do diagnóstico anterior. Na tela, falhas e avisos vêm primeiro; os
  itens certos ficam recolhidos.
- Bateria: carga, saúde (capacidade atual x de fábrica) e limite de
  carga da BIOS da ASUS nos três valores do MyASUS (60, 80 e 100%), com
  "carregar até 100% uma vez". O limite é reaplicado ao abrir, ao acordar,
  ao ligar ou tirar da tomada e ao desligar o Windows.
- Drivers: compara drivers e BIOS instalados com o site de quem
  fabrica a peça quando dá. A placa NVIDIA vem direto da NVIDIA (o serviço da
  página de drivers, pelo nome da placa). O resto (Intel, áudio, rede,
  chipset, teclado) e a BIOS vêm da página de suporte da ASUS para o modelo:
  esses fabricantes só entregam drivers de notebook por ela, e a Intel
  bloqueia programas que leem o site dela (erro 403). Se o site da NVIDIA não
  responder, fica o driver da ASUS. Itens da ASUS sem comparação aparecem
  explicados: "sem essa peça" (a ASUS lista as peças de todas as versões do
  modelo), "pela loja" (apps da Microsoft Store) e "não instalado" (apps
  opcionais). "Atualizar tudo" cria um ponto de restauração (pelo agente, e confere na
  lista do Windows; se já houver um das últimas 24 h, vale ele) e instala os
  drivers novos em ordem (chipset primeiro, utilitários por último) com os
  instaladores oficiais, esperando cada um terminar; pacotes só com .inf vão
  pelo pnputil. A BIOS fica de fora e é baixada à mão. Só links https da
  asus.com e da nvidia.com.
  O resumo da última verificação (data e nomes) fica no `config.json` e aparece
  ao reabrir; para instalar é preciso verificar de novo.
- Personalização, em cinco partes: Aparência, Barra do Mac, Papel de
  parede, Windows e ASUS. Só a parte aberta lê o que precisa.
  Aparência: vale na hora, sem reabrir. Cinco visuais prontos, cada um com miniatura
  (Grafite: escuro, ciano, cantos suaves; Terminal: preto, verde, fonte de
  terminal e cantos retos; Papel: claro, azul, cantos redondos; Vidro claro e
  Vidro escuro: inspirados no macOS, com a aba escolhida em pílula azul e as
  opções como pílula num trilho cinza), espaçamento compacto e texto maior.
  As fontes dos visuais (Barlow, Inter, DM Sans, JetBrains Mono e IBM Plex
  Mono, todas SIL OFL 1.1) vão dentro do .exe, em pesos fixos: nenhuma
  atualização do Windows ou de outro programa as tira do lugar
  (`src/PerfilCerto/Fontes`, com as licenças).
  Serviços da ASUS (parte ASUS): desativa só os de telemetria,
  propaganda e atualização de apps (análise e diagnóstico do sistema do
  MyASUS, Software Manager, Live Update, verificador de atualizações, ASUS
  Link e ASUS Switch), guardando o tipo de inicialização de antes para
  reativar como estava. ASUS Optimization (teclas Fn), AsusAppService,
  Armoury Crate e os drivers da BIOS nunca entram. Pelo agente, com a lista
  fechada.
- Iniciar com o Windows (aba Sobre): uma entrada em "Executar" do usuário abre
  esta versão na bandeja e aplica o último perfil.
- Janela sem administrador: o que exige administrador (BIOS da ASUS, clocks da
  placa, planos de energia, serviços da NVIDIA, o ponto de restauração e a troca do
  .exe na atualização) fica com o agente, este mesmo .exe aberto com `--agente` pela
  tarefa agendada "PerfilCerto agente". O agente só atende o próprio
  PerfilCerto, por um pipe que só o seu usuário abre, e só faz uma lista
  fechada de operações com os mesmos limites do programa (AgentPolicy). Assim
  outros programas, como o Claude, conseguem clicar na janela. Sem o agente, o
  programa abre como administrador, como antes. O agente escreve em
  `agente.log`.
- Programa protegido: com o .exe em Arquivos de Programas, só administradores
  podem trocá-lo. A atualização baixa e confere o arquivo ali mesmo, e o agente
  conserta a permissão que as versões até a alpha.74 deixavam. Nada é extraído em
  `%TEMP%\.net`: as DLLs do WPF ficam em `%LOCALAPPDATA%\PerfilCerto\nativo`, e o
  agente não usa nenhuma delas. Numa pasta comum (Downloads, por exemplo) essa
  proteção não existe.
- Atualização pela aba Sobre: procura nas Releases, baixa só ao clicar,
  confere o SHA-256 e reabre na versão nova.
- Aparência do Mac (Personalização, parte Barra do Mac): o MacShell (barra superior, dock, busca com
  Alt+Espaço e widgets no estilo do macOS) agora vem dentro do PerfilCerto.
  Roda num processo separado, este mesmo .exe aberto com `--aparencia`, sem
  administrador: fechar ou atualizar o PerfilCerto não derruba a barra, e um
  travamento da barra não mexe nos perfis. "Passar para o PerfilCerto" fecha o
  MacShell.exe antigo, guarda o atalho dele da inicialização e abre a mesma
  barra, com as mesmas configurações (`%LOCALAPPDATA%\MacShell`); "Voltar para
  o MacShell.exe" desfaz. Antes de uma atualização a barra fecha e a versão
  nova a reabre. Código em `src/PerfilCerto.Aparencia`.
  Na mesma parte: as opções da barra e do dock (tema, tamanho dos ícones,
  widgets, bateria, tecla Windows, dock com janela maximizada), gravadas no
  `config.txt` do MacShell. O dock que se esconde (o padrão) não reserva
  espaço na tela: cada mudança nesse espaço faz o Windows parar todas as janelas
  por uns 0,65 s (medido em 24/12/2026). Por isso ele também se esconde com uma
  janela encaixada que chegue até ele. Atalhos do dock para apps da Loja
  continuam abrindo depois que o app se atualiza (`Sistema/AppDaLoja.cs`). Na parte Papel de parede: a imagem (área de trabalho e tela de
  bloqueio, com "voltar ao anterior"). Papel de parede animado: um vídeo em
  loop, sem som, atrás dos ícones de todas as telas (desenhado pelo MacShell,
  `Interface/PapelAnimado.cs`; no Windows 11 24H2 em diante, dentro de uma
  moldura em camadas, o mesmo lugar que o Lively Wallpaper usa; se o Windows puser o papel de parede por cima, ao trocar a imagem, ele volta para baixo em uns 2 s); roda num processo
  próprio (`Inicio/ProcessoDoPapel.cs`), que fecha com um jogo aberto para devolver a memória e volta depois dele,
  e também depois de 3 min com todas as telas cobertas (volta quando uma aparece)
  (jogos: os que o Windows reconhece e os das pastas da Steam, Epic e Ubisoft, onde qualquer programa conta: `Sistema/Jogos.cs`); fica parado com a tela bloqueada
  ou apagada, tela cheia, janela maximizada (só na tela dela), perfil Economia, testes do PerfilCerto e, se escolhido, na bateria.
  Os widgets de desempenho também param com um programa maximizado na tela deles e voltam em até 4 s.
  Galeria: lê uma pasta (a escolhida, ou `Documents\MacShell\Papeis de parede`,
  ou Imagens) e mostra a miniatura de cada imagem e vídeo; um clique aplica
  (imagem: área de trabalho e tela de bloqueio; vídeo: papel animado).
- Ajustes do Windows (Personalização, parte Windows): os que o instalador do MacShell fazia, um por
  um, com aplicar e desfazer (tema escuro, transparência, barra do Windows
  oculta, tela de bloqueio direto na senha e sem notícias, agendamento de GPU,
  Modo de Jogo, inicialização sem espera, menus rápidos, sem Widgets, busca sem
  web, sem sugestões). O valor de antes fica no `backup.json` do MacShell, o
  mesmo do instalador e do DESFAZER.bat. Os três de máquina (agendamento de GPU,
  tela de bloqueio e Widgets) vão pelo agente, que só aceita esses valores.
- Canal de estado: o PerfilCerto publica, só para leitura, o que já mede
  (perfil, testes, bateria, temperaturas, placa NVIDIA). A barra do Mac usa
  esses dados em vez de medir de novo. Formato em `CANAL-DE-ESTADO.md`.

## O que ainda fica na versão Python (0.5.4)

Edição do perfil Manual. As próximas etapas trazem essas partes para cá.

## Baixar

Em **Releases**, a pré-versão "PerfilCerto 1.0.0-alpha (prévia em C#)",
arquivo `PerfilCerto-v1.exe`. É um arquivo só, com o .NET embutido: não
precisa instalar nada. Na primeira abertura ele instala o agente, e o Windows
pede a confirmação de administrador uma vez. Antes de abrir,
**saia da versão Python** pelo menu do ícone dela.
Ele não é comprimido (cerca de 200 MB em vez de 83): comprimido, cada processo descompacta o .NET na
própria memória. Medido em 24/12/2026 só com a janela, dados de teste: 117 MB de memória privada em vez de 181.

## Organização do código

| Pasta | O que tem |
|---|---|
| `src/PerfilCerto.Core/Hardware/AsusAcpi.cs` | BIOS da ASUS (ATKACPI): modos, sensores, ventoinhas, curvas, modo Eco |
| `src/PerfilCerto.Core/Hardware/Nvml.cs` | Driver da NVIDIA (NVML): sensores, offsets e limite de clock |
| `src/PerfilCerto.Core/Hardware/PowerPlans.cs` | Planos de energia pela API do Windows (powrprof.dll) |
| `src/PerfilCerto.Core/Hardware/CpuSensors.cs` | Uso, clock e consumo da CPU (contadores PDH) |
| `src/PerfilCerto.Core/Hardware/NvServices.cs` | Serviços da NVIDIA (modo Eco) |
| `src/PerfilCerto.Core/Hardware/RestorePoint.cs` | Ponto de restauração do Windows antes de instalar drivers |
| `src/PerfilCerto.Core/Hardware/Apps.cs` | Programas que brigam com o PerfilCerto (G-Helper etc.) |
| `src/PerfilCerto.Core/Core/Config.cs` | `config.json` compartilhado com a versão Python. Grava só o que mudou; arquivo estragado vira cópia `config.json.ruim-DATA` |
| `src/PerfilCerto/AgentMode.cs` | Os modos sem janela e com administrador: o agente e a instalação dele |
| `src/PerfilCerto.Core/Core/WpfNative.cs` | Carrega as DLLs nativas do WPF sem passar pela pasta temporária |
| `src/PerfilCerto.Core/Hardware/ProtectedFile.cs` | Conserta a permissão do .exe: só administradores podem trocá-lo |
| `src/PerfilCerto.Core/Core/SensorPace.cs` | De quanto em quanto tempo a janela lê os sensores e o lugar de cada leitura no gráfico |
| `src/PerfilCerto.Core/Core/FreezeWatch.cs` | Mede as travadas da janela e o que a thread dela fez nesse tempo |
| `src/PerfilCerto.Core/Core/BenchRestore.cs` | O que dizer sobre a volta ao perfil de antes, no fim da pontuação |
| `src/PerfilCerto.Core/Core/ProfileService.cs` | Resolver e aplicar perfis (fonte, Eco, ventoinhas) |
| `src/PerfilCerto.Core/Core/Fans.cs`, `GpuEco.cs` | Regras das curvas de ventoinha e do modo Eco |
| `src/PerfilCerto.Core/Hardware/NvidiaDevice.cs` | Reiniciar a placa NVIDIA quando ela volta do Eco sem responder |
| `src/PerfilCerto/` | O aplicativo WPF: `App.xaml.cs`, janela em `UI/`, ícone em `Tray/` |
| `src/PerfilCerto.Aparencia/` | O MacShell (aparência do Mac), aberto com `--aparencia` por `Program.cs`. Pastas: `Inicio` (abertura, vigia e processo do papel animado), `Config` (config.txt, dock.txt, tema), `Dados` (sensores, canal de estado, apps instalados), `Sistema` (chamadas do Windows, janelas, monitores, ícones) e `Interface` (barra, dock, widgets, menus, busca, papel animado) |
| `src/PerfilCerto.Core/Core/MacShellHost.cs`, `StatusFeed.cs` | Ligar, desligar e reabrir o MacShell; canal de estado |
| `tests/PerfilCerto.Tests/` | Testes (protocolo da BIOS igual ao da versão Python, config, regras) |

## Gerar no próprio PC

Com o .NET 10 SDK instalado, dentro desta pasta:

```
dotnet test tests/PerfilCerto.Tests
dotnet publish src/PerfilCerto -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

O GitHub faz isso sozinho a cada envio (Actions > "Gerar PerfilCerto v1").

Regras de código: veja [PRINCIPIOS.md](PRINCIPIOS.md) (SOLID, DRY, KISS e YAGNI aplicados ao projeto).

# PerfilCerto

Perfis de desempenho automáticos para notebooks **Intel + NVIDIA** no Windows.
Versão 0.5.1 (correções):
- A janela não some mais sozinha: ela só vai para o ícone quando é
  minimizada de verdade (antes, tela bloqueada ou outra janela por cima
  também a escondiam), e só a janela do programa é escondida ou fechada
  (antes, uma aba do navegador com "PerfilCerto" no título também era).
- Troca de perfil em segundo plano, com o tempo na tela; serviços da NVIDIA
  parados e religados pelo `sc` (bem mais rápido que o PowerShell); o
  perfil Manual não regrava mais o plano de energia a cada troca.
- Aviso quando o G-Helper, o Armoury Crate ou o Afterburner estão abertos
  (eles brigam com o PerfilCerto e deixam as trocas lentas).
- Registro de eventos (`perfilcerto.log`, com o tempo de cada etapa da
  troca de perfil) e de quedas (`falhas.log`), na pasta de dados.

Versão 0.5:
- **PerfilCerto.exe**: um arquivo só, como o G-Helper. Pede administrador ao
  abrir e não abre nenhuma janela preta de terminal. Quem usa o código-fonte
  pode abrir pelo `PerfilCerto.pyw`, que também não abre terminal.
- **Perfil Manual**: modo base da ASUS, turbo, preferência de energia, clock
  máximo da CPU e da GPU (escolhido pelo consumo medido), offsets da GPU até
  o aprovado na otimização e curvas de ventoinha próprias, nunca abaixo da
  curva de fábrica do modo Silencioso.
- **Perfis de fábrica × PerfilCerto**: uma chave alterna entre os modos
  oficiais da ASUS (com o plano Equilibrado do Windows e a GPU sem ajustes) e
  os perfis medidos pelo programa. A pontuação compara os seis de uma vez.
- **Curva da CPU nova**: o Equilibrado usa o modo Silencioso da ASUS com o
  turbo ligado quando isso economiza sem cortar mais de 15% da CPU nem 10% da
  GPU. A medição é feita na ordem Equilibrado, Silencioso, Equilibrado, com
  espera para esfriar antes de cada uma; se as duas do Equilibrado não
  baterem, nada é mudado.

Histórico das versões anteriores: `versoes/v0.4/README.md`.

O programa testa a placa de vídeo sob carga, encontra o maior ajuste de clock
que continua estável e monta três perfis: **Economia**, **Equilibrado** e
**Desempenho**. Nunca altera voltagem, potência máxima ou limites de
temperatura do fabricante. Limites de CPU e de GPU só REDUZEM o que o
fabricante permite.

## Requisitos (versão 0.5)

- Windows 10 ou 11
- Processador Intel
- GPU NVIDIA RTX série 20 ou mais nova, driver **555 ou mais recente**
- Pelo .exe: nada além disso. Pelo código-fonte: Python 3.10 ou mais novo
  (não precisa instalar nenhum pacote extra)
- Permissão de administrador
- Microsoft Edge (já vem no Windows) para a janela do programa

## Os três perfis

| Perfil | Princípio | Como é definido |
|---|---|---|
| Economia | Consumir o mínimo (código, vídeo, navegador) | Turbo da CPU desligado, preferência de energia 80, núcleos E preferidos, GPU no ponto mais eficiente da curva; opcional: placa dedicada desligada (modo Eco da ASUS) |
| Equilibrado | Só o necessário, sem cortes agressivos | Turbo eficiente; GPU no limite de clock de melhor desempenho por watt com pelo menos 85% do máximo; modo Silencioso ou Equilibrado da ASUS, o que a curva da CPU medir como melhor |
| Desempenho | Tudo, dentro dos limites do fabricante | Turbo agressivo, preferência 0, GPU sem limite de clock com o maior ganho estável, CPU com os limites de fábrica |
| Manual | O que você escolher | Editado na aba Perfis, dentro das faixas que o programa confirmou neste notebook |

Em notebooks ASUS, cada perfil também troca o modo da própria ASUS (Economia =
Silencioso, Equilibrado = Silencioso ou Equilibrado, Desempenho = Turbo), que aplica os
limites de potência e as curvas de ventoinha de fábrica. Feche o G-Helper e o
Armoury Crate para eles não trocarem o modo por conta própria.

Os limites vêm de **varreduras de eficiência**: o programa roda o teste da GPU
em 7 limites de clock e mede desempenho e consumo em cada um. No fim, a
curva da CPU mede o Equilibrado no modo Equilibrado e no Silencioso da ASUS
(com o turbo ligado). O Silencioso tem um limite de potência de fábrica menor:
tarefas leves continuam chegando ao clock máximo e só a carga pesada e longa
é contida.

O teste da GPU roda no modo Turbo da ASUS (ventoinhas no máximo de fábrica),
para a temperatura não interromper a busca antes da hora.

## Como usar

1. Ligue o notebook na tomada e feche jogos e programas pesados.
   Zere ou feche outros programas de ajuste (G-Helper, Afterburner).
2. Dê dois cliques em `PerfilCerto.exe` (ou em `PerfilCerto.pyw`, pelo
   código-fonte) e aceite o pedido de administrador do Windows.
3. A janela do PerfilCerto abre. Na aba **02 Otimização**, clique em
   **Iniciar** (30 a 60 min) ou **Modo rápido** (cerca de metade).
4. No fim, o perfil Equilibrado é ativado. Troque de perfil na aba **03 Perfis**
   ou pelo ícone perto do relógio. Fechar ou minimizar a janela deixa o
   programa no ícone; "Sair" no menu do ícone encerra tudo.
5. Na aba **07 Pontuação**, compare os três perfis (~12 min), ou os de
   fábrica com os do PerfilCerto (~24 min).
6. Cada execução gera um relatório em
   `%LOCALAPPDATA%\PerfilCerto\relatorios\AAAA-MM-DD_HHMMSS\`, que também
   aparece na aba **05 Relatórios**.

**Antes da primeira otimização, rode o Diagnóstico** (aba **06**, ou
`python run.py --diagnostico`): em cerca de 30 segundos ele confere quais
funções funcionam neste PC, sem otimizar nada, e desliga as que falharem.
O botão **Exportar .txt** salva o resultado, junto com as informações do
sistema, na pasta Downloads (`PerfilCerto_diagnostico_<data>.txt`), pronto
para enviar a quem for ajudar. Qualquer relatório da aba 05 também pode ser
exportado.

**Gerar o .exe:** o GitHub gera sozinho a cada envio (Actions > "Gerar
PerfilCerto.exe" > Artifacts). Para gerar no próprio PC: `pip install
pyinstaller`, `python build/gerar_icone.py`, `python build/gerar_versao.py` e
`pyinstaller --noconfirm build/PerfilCerto.spec` (sai em `dist/`).

Para ver a interface sem alterar nada no PC: `python run.py --demo`
(hardware simulado, funciona até sem placa NVIDIA).

Durante o teste a tela pode piscar: é o driver de vídeo reiniciando quando um
clock fica alto demais. Isso faz parte da busca. Se o PC travar, reinicie e
abra o PerfilCerto de novo: ele continua de onde parou e marca o valor que
travou como reprovado.

### Linha de comando

| Comando | O que faz |
|---|---|
| `python run.py` | Abre a janela do programa |
| `python run.py --demo` | Abre a janela com hardware simulado |
| `python run.py --cli` | Menu em modo texto (`--cli --rapido` para passos curtos) |
| `python run.py --aplicar desempenho` | Aplica um perfil (`economia`, `equilibrado`, `desempenho`) |
| `python run.py --aplicar-salvo` | Aplica o último perfil escolhido |
| `python run.py --bandeja` | Abre só no ícone perto do relógio, sem janela (o mesmo que `bandeja.pyw`) |
| `python run.py --diagnostico` | Diagnóstico rápido das funções (~30 s, não otimiza nada) |
| `python run.py --restaurar` | Desfaz tudo e volta ao padrão de fábrica |

## Estrutura do código

| Arquivo | Função |
|---|---|
| `perfilcerto/safety.py` | Todos os limites de segurança, num só lugar |
| `perfilcerto/tuner.py` | Algoritmo de busca, margem e checkpoint (sem acesso ao hardware) |
| `perfilcerto/nvml.py` | Leitura e ajuste da GPU pela NVML do driver |
| `perfilcerto/gpu_stress.py` | Teste de estresse CUDA (kernels em PTX) |
| `perfilcerto/cpu_stress.py` | Carga na CPU para validar o perfil Desempenho |
| `perfilcerto/hardware.py` | Liga o algoritmo ao hardware real |
| `perfilcerto/profiles.py` | Monta, salva e aplica os três perfis |
| `perfilcerto/windows.py` | Planos de energia, log de eventos, admin, inicialização |
| `perfilcerto/engine.py` | Operações sem interface: otimizar, aplicar, restaurar, relatórios |
| `perfilcerto/server.py` | Servidor local da janela, com token de segurança |
| `perfilcerto/ui/index.html` | A interface (HTML, CSS e JS num arquivo só) |
| `perfilcerto/sensors.py` | Leitura contínua de CPU, RAM e GPU |
| `perfilcerto/sysinfo.py` | Informações do sistema |
| `perfilcerto/demo.py` | Hardware simulado do modo demonstração |
| `perfilcerto/tray.py` | Ícone na bandeja (API do Windows via ctypes) |
| `perfilcerto/diagnostics.py` | Diagnóstico rápido e mapa de funções liberadas |
| `perfilcerto/asus.py` | Módulo ASUS (interface ACPI da BIOS) |
| `perfilcerto/benchmark.py` | Pontuação |
| `perfilcerto/cpu_sweep.py` | Curva da CPU (modo Silencioso x Equilibrado da ASUS no perfil Equilibrado) |
| `perfilcerto/fans.py` | Curvas de ventoinha do perfil Manual (piso do Silencioso de fábrica) |
| `PerfilCerto.pyw` | Abre o programa sem janela de terminal |
| `build/` | Receita do PyInstaller para gerar o PerfilCerto.exe |
| `perfilcerto/ui/render.html` | Teste 3D da pontuação (WebGL 2) |
| `perfilcerto/gpu_eco.py` | Modo Eco: desligar e religar a placa dedicada com segurança |
| `perfilcerto/app.py` | Ponto de entrada e menu de texto |
| `tests/test_tuner.py` | Testes do algoritmo com GPU simulada |
| `tests/test_v02.py` | Cancelamento, relatórios e segurança do servidor |
| `tests/test_v03.py` | Escolha dos limites por eficiência, relatórios, bandeja |
| `tests/test_v04.py` | Protocolo ASUS, funcionalidade reduzida, pontuação |
| `tests/test_v041.py` | Modo Eco, aviso de perfis antigos, teste 3D |
| `tests/test_v05.py` | Curva da CPU por modo, perfil Manual, ventoinhas, perfis de fábrica |

Rodar os testes (funciona em qualquer sistema):

```
python -m unittest discover -s tests -v
```

## Licença

GPL-3.0 ou posterior. Antes de distribuir, coloque o texto completo da licença
no arquivo `LICENSE` (https://www.gnu.org/licenses/gpl-3.0.txt).

## Aviso

Use por sua conta e risco. O PerfilCerto se limita às faixas que o driver da
NVIDIA declara como permitidas e não mexe em voltagem nem em potência, mas
nenhum ajuste de clock é garantido para todo hardware.

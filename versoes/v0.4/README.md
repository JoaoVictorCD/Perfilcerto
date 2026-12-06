# PerfilCerto

Perfis de desempenho automáticos para notebooks **Intel + NVIDIA** no Windows.
Versão 0.4.4: a pontuação avisa quando o turbo da CPU parece contido (o
Desempenho quase não passa do Economia num núcleo), e o relatório marca como
reprovado o passo de memória em que a banda caiu.

Versão 0.4.3: o ajuste da GPU tenta de novo, com a conexão com o driver
reaberta, quando a NVIDIA responde "erro desconhecido" (código 999), o que
acontece logo depois de a placa acordar ou ser religada; correção de um erro
no registro da bandeja.

Versão 0.4.2: teste 3D na pontuação (uma paisagem traçada por raios e 23,6
milhões de triângulos em 1920x1080, com FPS medido como num benchmark de
jogos), teste da GPU no modo Turbo da ASUS e curva da CPU pela preferência de
energia do Windows. O PerfilCerto não escreve mais limites de potência na
BIOS: no notebook de teste, a BIOS manteve o limite até reiniciar.

Versão 0.4.1: curva de eficiência da CPU (o Equilibrado ganha um limite de
CPU medido no próprio notebook), Economia no ponto mais eficiente da GPU,
opção de desligar a placa dedicada no Economia (modo Eco da ASUS), aviso de
perfis antigos e uma pontuação mais justa (aquecimento, espera para esfriar e
marcação de limite térmico).

Versão 0.4: módulo ASUS (temperatura real da CPU, ventoinhas e o modo
Silencioso/Equilibrado/Turbo da ASUS trocando junto com o perfil),
pontuação para comparar os perfis, e um programa só: fechar ou minimizar a
janela deixa o PerfilCerto no ícone perto do relógio. Em notebooks de outras
marcas, o programa libera só o que o diagnóstico confirmar.
O programa testa a placa de vídeo sob carga, encontra o maior ajuste de clock
que continua estável e monta três perfis: **Economia**, **Equilibrado** e
**Desempenho**. Nunca altera voltagem, potência máxima ou limites de
temperatura do fabricante. Limites de CPU e de GPU só REDUZEM o que o
fabricante permite.

## Requisitos (versão 0.4)

- Windows 10 ou 11
- Processador Intel
- GPU NVIDIA RTX série 20 ou mais nova, driver **555 ou mais recente**
- Python 3.10 ou mais novo (não precisa instalar nenhum pacote extra)
- Permissão de administrador
- Microsoft Edge (já vem no Windows) para a janela do programa

## Os três perfis

| Perfil | Princípio | Como é definido |
|---|---|---|
| Economia | Consumir o mínimo (código, vídeo, navegador) | Turbo da CPU desligado, preferência de energia 80, núcleos E preferidos, GPU no ponto mais eficiente da curva; opcional: placa dedicada desligada (modo Eco da ASUS) |
| Equilibrado | Só o necessário, sem cortes agressivos | Turbo eficiente; GPU no limite de clock e CPU na preferência de energia (50, 70 ou 85) de melhor desempenho por watt que ainda entregam pelo menos 85% do máximo |
| Desempenho | Tudo, dentro dos limites do fabricante | Turbo agressivo, preferência 0, GPU sem limite de clock com o maior ganho estável, CPU com os limites de fábrica |

Em notebooks ASUS, cada perfil também troca o modo da própria ASUS (Economia =
Silencioso, Equilibrado = Equilibrado, Desempenho = Turbo), que aplica os
limites de potência e as curvas de ventoinha de fábrica. Feche o G-Helper e o
Armoury Crate para eles não trocarem o modo por conta própria.

Os limites vêm de **varreduras de eficiência**: o programa roda o teste da GPU
em 7 limites de clock e mede desempenho e consumo em cada um. No fim, faz o
mesmo com a CPU no perfil Equilibrado: espera a CPU esfriar e mede com a
preferência de energia (EPP) do Windows em 50, 70 e 85. Tarefas leves
continuam chegando ao clock máximo; em carga pesada e longa, uma EPP maior
faz o processador escolher clocks menores, que gastam bem menos.

O teste da GPU roda no modo Turbo da ASUS (ventoinhas no máximo de fábrica),
para a temperatura não interromper a busca antes da hora.

## Como usar

1. Ligue o notebook na tomada e feche jogos e programas pesados.
   Zere ou feche outros programas de ajuste (G-Helper, Afterburner).
2. Dê dois cliques em `run.py` e aceite o pedido de administrador do Windows.
3. A janela do PerfilCerto abre. Na aba **02 Otimização**, clique em
   **Iniciar** (30 a 60 min) ou **Modo rápido** (cerca de metade).
4. No fim, o perfil Equilibrado é ativado. Troque de perfil na aba **03 Perfis**
   ou pelo ícone perto do relógio. Fechar ou minimizar a janela deixa o
   programa no ícone; "Sair" no menu do ícone encerra tudo.
5. Na aba **07 Pontuação**, compare os três perfis (~3 min).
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
| `perfilcerto/cpu_sweep.py` | Curva de eficiência da CPU (preferência de energia do Equilibrado) |
| `perfilcerto/ui/render.html` | Teste 3D da pontuação (WebGL 2) |
| `perfilcerto/gpu_eco.py` | Modo Eco: desligar e religar a placa dedicada com segurança |
| `perfilcerto/app.py` | Ponto de entrada e menu de texto |
| `tests/test_tuner.py` | Testes do algoritmo com GPU simulada |
| `tests/test_v02.py` | Cancelamento, relatórios e segurança do servidor |
| `tests/test_v03.py` | Escolha dos limites por eficiência, relatórios, bandeja |
| `tests/test_v04.py` | Protocolo ASUS, funcionalidade reduzida, pontuação |
| `tests/test_v041.py` | Curva da CPU, modo Eco, aviso de perfis antigos, teste 3D |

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

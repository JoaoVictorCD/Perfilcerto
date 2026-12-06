# PerfilCerto

Perfis de desempenho automáticos para notebooks **Intel + NVIDIA** no Windows.
Versão 0.2: interface gráfica com monitor em tempo real, seletor de perfis,
informações do sistema e histórico de relatórios.
O programa testa a placa de vídeo sob carga, encontra o maior ajuste de clock
que continua estável e monta três perfis: **Economia**, **Equilibrado** e
**Desempenho**. Nunca altera voltagem, potência máxima ou limites de
temperatura do fabricante.

## Requisitos (versão 0.2)

- Windows 10 ou 11
- Processador Intel
- GPU NVIDIA RTX série 20 ou mais nova, driver **555 ou mais recente**
- Python 3.10 ou mais novo (não precisa instalar nenhum pacote extra)
- Permissão de administrador
- Microsoft Edge (já vem no Windows) para a janela do programa

## Como usar

1. Ligue o notebook na tomada e feche jogos e programas pesados.
   Zere ou feche outros programas de ajuste (G-Helper, Afterburner).
2. Dê dois cliques em `run.py` e aceite o pedido de administrador do Windows.
3. A janela do PerfilCerto abre. Na aba **02 Otimização**, clique em
   **Iniciar** (30 a 60 min) ou **Modo rápido** (cerca de metade).
4. No fim, o perfil Equilibrado é ativado. Troque de perfil na aba **03 Perfis**.
5. Cada execução gera um relatório em
   `%LOCALAPPDATA%\PerfilCerto\relatorios\AAAA-MM-DD_HHMMSS\`, que também
   aparece na aba **05 Relatórios**.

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
| `python run.py --aplicar-salvo` | Aplica o último perfil escolhido (usado na inicialização) |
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
| `perfilcerto/app.py` | Ponto de entrada e menu de texto |
| `tests/test_tuner.py` | Testes do algoritmo com GPU simulada |
| `tests/test_v02.py` | Cancelamento, relatórios e segurança do servidor |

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

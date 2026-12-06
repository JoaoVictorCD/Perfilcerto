# PerfilCerto

Perfis de desempenho automáticos para notebooks **Intel + NVIDIA** no Windows.
O programa testa a placa de vídeo sob carga, encontra o maior ajuste de clock
que continua estável e monta três perfis: **Economia**, **Equilibrado** e
**Desempenho**. Nunca altera voltagem, potência máxima ou limites de
temperatura do fabricante.

## Requisitos (versão 0.1)

- Windows 10 ou 11
- Processador Intel
- GPU NVIDIA RTX série 20 ou mais nova, driver **555 ou mais recente**
- Python 3.10 ou mais novo (não precisa instalar nenhum pacote extra)
- Permissão de administrador

## Como usar

1. Ligue o notebook na tomada e feche jogos e programas pesados.
2. Dê dois cliques em `run.py` (ou rode `python run.py` no Prompt de Comando).
3. Aceite o pedido de administrador do Windows.
4. Escolha **1) Otimizar automaticamente**. O teste leva de 30 a 60 minutos.
   Use `python run.py --rapido` para passos mais curtos (menos rigoroso).
5. No fim, o perfil Equilibrado é ativado e o relatório fica em
   `%LOCALAPPDATA%\PerfilCerto\relatorio.txt`.

Durante o teste a tela pode piscar: é o driver de vídeo reiniciando quando um
clock fica alto demais. Isso faz parte da busca. Se o PC travar, reinicie e
abra o PerfilCerto de novo: ele continua de onde parou e marca o valor que
travou como reprovado.

### Linha de comando

| Comando | O que faz |
|---|---|
| `python run.py` | Abre o menu |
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
| `perfilcerto/app.py` | Menu e orquestração |
| `tests/test_tuner.py` | Testes do algoritmo com GPU simulada |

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

# PerfilCerto

Perfis de desempenho para notebooks ASUS no Windows: **Economia**, **Equilibrado** e **Desempenho**,
medidos e ajustados no próprio notebook, além dos perfis de fábrica da ASUS.

> [!WARNING]
> **Testado só no ASUS TUF Gaming F16 (FX608JHR)**: i5-14450HX, RTX 5050 Laptop, BIOS FX608JHR.312.
> O programa grava na BIOS da ASUS e mexe nos clocks da placa de vídeo. Em outro modelo, os mesmos
> comandos podem significar outra coisa.
> Versão de teste (alpha), **sem garantia: use por sua conta e risco**.

### [⬇ Baixar o PerfilCerto para Windows](https://github.com/JoaoVictorCD/Perfilcerto/releases/latest/download/PerfilCerto-v1.exe)

Um arquivo só, com cerca de 200 MB. Depois de baixar, siga [Instalar](#instalar).

## O que ele faz

| Aba | Para que serve |
|---|---|
| Monitor | Temperatura, uso, clock e consumo da CPU e da placa de vídeo, ventoinhas e memória |
| Perfis | Troca de perfil, do PerfilCerto ou de fábrica, com a placa dedicada desligada no Economia |
| Otimizar | Procura o clock estável da placa de vídeo e mede a curva da CPU |
| Pontuação | Compara os perfis com um teste 3D próprio e faz teste de estresse |
| Diagnóstico | Confere em uns 15 segundos se cada função responde |
| Bateria | Saúde da bateria e limite de carga (60, 80 ou 100%) e troca de perfil ao sair da tomada |
| Drivers | Compara e instala drivers dos sites oficiais da ASUS e da NVIDIA |
| Personalização | Visual do programa, barra no estilo do Mac, papel de parede animado e ajustes do Windows |
| Sobre | Versão, atualização e iniciar com o Windows |

## O que funciona em cada notebook

| Notebook | O que fica liberado |
|---|---|
| ASUS TUF F16 FX608JHR | Tudo |
| Outro ASUS | Sensores, diagnóstico, perfis de fábrica e limite de carga |
| PC de mesa com placa-mãe ASUS | Sensores, diagnóstico e, com placa NVIDIA, pontuação do computador como ele está |
| Outra marca | Só sensores e diagnóstico |

Essa trava existe só na versão 1.0. As versões antigas em Python (`PerfilCerto.exe`, `v0.x`) **não têm a
trava** e não recebem mais novidades: não use em outro modelo.

## Instalar

1. Baixe o [PerfilCerto-v1.exe](https://github.com/JoaoVictorCD/Perfilcerto/releases/latest/download/PerfilCerto-v1.exe), sempre da versão mais recente.
2. De preferência, guarde o arquivo numa pasta dentro de **Arquivos de Programas**. Lá, só
   administradores podem trocá-lo.
3. Abra. O Windows pede administrador uma vez, para instalar o agente que faz os ajustes de hardware.

O passo a passo completo, com a conferência do arquivo e como desinstalar, está no
[guia de uso](docs/guia-de-uso.md).

## Documentação

| Para quem usa | |
|---|---|
| [Guia de uso](docs/guia-de-uso.md) | Instalar, usar cada aba, atualizar, desinstalar e resolver problemas |
| [Personalização](docs/personalizacao.md) | Visuais, barra do Mac, papel de parede, ajustes do Windows e serviços da ASUS |
| [Segurança e limites](docs/seguranca.md) | O que o programa nunca faz, o agente, a internet e os seus dados |

| Para quem quer entender ou programar | |
|---|---|
| [Otimização e pontuação](docs/otimizacao-e-pontuacao.md) | Como os clocks são testados e como as notas são calculadas |
| [Arquitetura](docs/arquitetura.md) | Organização do código, como compilar e como uma versão é publicada |
| [Princípios de código](versoes/v1.0/PRINCIPIOS.md) | SOLID, DRY, KISS e YAGNI aplicados ao projeto |
| [Canal de estado](versoes/v1.0/CANAL-DE-ESTADO.md) | Como outro programa lê os dados do PerfilCerto |
| [Histórico das versões](docs/historico.md) | O que cada versão trouxe e onde está o código dela |

## Licença

Software livre, sob a [GPL-3.0](LICENSE). As fontes incluídas usam a SIL Open Font License 1.1
([detalhes](versoes/v1.0/src/PerfilCerto/Fontes/LEIAME.txt)).

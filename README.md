# PerfilCerto

> [!WARNING]
> **Testado só no ASUS TUF Gaming F16 (FX608JHR)**: i5-14450HX, RTX 5050 Laptop, BIOS FX608JHR.312.
> O programa grava na BIOS da ASUS (modo, ventoinhas, modo Eco, limite de carga) e mexe nos clocks
> da placa de vídeo. Em outro modelo, os mesmos comandos podem significar outra coisa. Por isso a
> versão 1.0, **em outro notebook ASUS, libera só os perfis de fábrica e o limite de carga**
> (comandos padrão da ASUS) e, **em outras marcas, só lê sensores e roda o diagnóstico**. As versões
> antigas em Python (pastas `v0.x`) não têm essa trava: não use em outro modelo.
>
> Versão de teste (alpha). Software livre (GPL-3.0), **sem garantia: use por sua conta e risco**.

Perfis de desempenho automáticos para notebooks: Economia, Equilibrado e Desempenho medidos e
ajustados no próprio notebook, além dos perfis de fábrica da ASUS.

## Versão atual: 1.0 (C#)

A versão principal é a nativa em C# (WPF), em `versoes/v1.0/`. Ela traz monitor, troca de perfil,
modo Eco, otimização da GPU e curva da CPU, pontuação 3D no estilo do 3DMark com notas por
objetivo, teste de estresse, ventoinhas próprias no Equilibrado, diagnóstico, limite de carga e
drivers da ASUS. Detalhes no [README da v1.0](versoes/v1.0/README.md).

Para usar: baixe o `PerfilCerto-v1.exe` na versão mais recente em **Releases** (confira o
`.sha256.txt`) e abra. Na primeira vez o Windows pede administrador uma vez, para instalar o agente
que faz os ajustes de hardware; a janela roda sem administrador. O programa procura versões novas sozinho, mas só baixa
quando você clica em "Atualizar".

Regras de código: [PRINCIPIOS.md](versoes/v1.0/PRINCIPIOS.md).

## Organização

Cada versão fica completa na sua própria pasta, e o histórico do git marca
cada uma com uma tag (`git tag` lista todas).

| Pasta | Versão | Novidades |
|---|---|---|
| `versoes/v0.1/` | 0.1.0 | Ajuste automático da GPU, 3 perfis, modo texto |
| `versoes/v0.2/` | 0.2.1 | Janela gráfica, monitor em tempo real, abas Perfis, Sistema e Relatórios, relatório por execução, cancelamento |
| `versoes/v0.3/` | 0.3.2 | Perfis por princípio com varredura de eficiência, ajustes oficiais de CPU (EPP e núcleos preferidos), ícone na bandeja, relatórios gravados a cada passo, diagnóstico rápido das funções e exportação em .txt |
| `versoes/v0.4/` | 0.4.4 | Aviso de turbo da CPU contido na pontuação. 0.4.3: Nova tentativa automática no erro 999 da NVIDIA. 0.4.2: Teste 3D na pontuação (FPS de uma paisagem e de 23,6 mi de triângulos), teste da GPU no modo Turbo, curva da CPU pela preferência de energia do Windows, sem limites de potência na BIOS. 0.4.1: curva de eficiência da CPU, Economia no ponto mais eficiente, modo Eco da GPU no Economia, aviso de perfis antigos, pontuação com aquecimento e espera térmica. Base 0.4.0: módulo ASUS (temperatura real, ventoinhas, modo da ASUS por perfil), funcionalidade reduzida em outras marcas, pontuação dos perfis, programa único com a bandeja |
| `versoes/v1.0/` | 1.0.0-alpha | Versão nativa em C# (a principal): veja acima |
| `versoes/v0.5/` | 0.5.4 | Tarefa de inicialização que abre também na bateria e não fecha o programa depois de 3 dias. 0.5.3: Lê as curvas de ventoinha de fábrica do TUF F16 (temperaturas repetidas). 0.5.2: Silencioso no Equilibrado a partir de 80% da CPU. 0.5.1: Janela não some mais sozinha, troca de perfil em segundo plano e mais rápida, aviso de programas que brigam (G-Helper), registro de quedas. 0.5.0: PerfilCerto.exe sem terminal, perfil Manual (ventoinhas, clocks, consumo), chave Fábrica ASUS × PerfilCerto, curva da CPU por modo da ASUS |

As versões em Python (v0.x) ficam como histórico: `PerfilCerto.pyw` na pasta de cada uma, com
instruções no `README.md` dela.

## Comandos úteis do git

```
git log --oneline      # histórico
git tag                # versões marcadas
git diff v0.1 v0.2     # o que mudou entre versões
```

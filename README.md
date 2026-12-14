# PerfilCerto

Perfis de desempenho automáticos para notebooks. Software livre (GPL-3.0).

## Organização

Cada versão fica completa na sua própria pasta, e o histórico do git marca
cada uma com uma tag (`git tag` lista todas).

| Pasta | Versão | Novidades |
|---|---|---|
| `versoes/v0.1/` | 0.1.0 | Ajuste automático da GPU, 3 perfis, modo texto |
| `versoes/v0.2/` | 0.2.1 | Janela gráfica, monitor em tempo real, abas Perfis, Sistema e Relatórios, relatório por execução, cancelamento |
| `versoes/v0.3/` | 0.3.2 | Perfis por princípio com varredura de eficiência, ajustes oficiais de CPU (EPP e núcleos preferidos), ícone na bandeja, relatórios gravados a cada passo, diagnóstico rápido das funções e exportação em .txt |
| `versoes/v0.4/` | 0.4.4 | Aviso de turbo da CPU contido na pontuação. 0.4.3: Nova tentativa automática no erro 999 da NVIDIA. 0.4.2: Teste 3D na pontuação (FPS de uma paisagem e de 23,6 mi de triângulos), teste da GPU no modo Turbo, curva da CPU pela preferência de energia do Windows, sem limites de potência na BIOS. 0.4.1: curva de eficiência da CPU, Economia no ponto mais eficiente, modo Eco da GPU no Economia, aviso de perfis antigos, pontuação com aquecimento e espera térmica. Base 0.4.0: módulo ASUS (temperatura real, ventoinhas, modo da ASUS por perfil), funcionalidade reduzida em outras marcas, pontuação dos perfis, programa único com a bandeja |
| `versoes/v0.5/` | 0.5.4 | Tarefa de inicialização que abre também na bateria e não fecha o programa depois de 3 dias. 0.5.3: Lê as curvas de ventoinha de fábrica do TUF F16 (temperaturas repetidas). 0.5.2: Silencioso no Equilibrado a partir de 80% da CPU. 0.5.1: Janela não some mais sozinha, troca de perfil em segundo plano e mais rápida, aviso de programas que brigam (G-Helper), registro de quedas. 0.5.0: PerfilCerto.exe sem terminal, perfil Manual (ventoinhas, clocks, consumo), chave Fábrica ASUS × PerfilCerto, curva da CPU por modo da ASUS |

Para usar: baixe o `PerfilCerto.exe` em **Actions > Gerar PerfilCerto.exe >
(execução mais recente) > Artifacts**, ou entre na pasta da versão mais nova e
dê dois cliques em `PerfilCerto.pyw`. Instruções completas no `README.md` de
cada versão.

## Comandos úteis do git

```
git log --oneline      # histórico
git tag                # versões marcadas
git diff v0.1 v0.2     # o que mudou entre versões
```

# Princípios de código do PerfilCerto

Os oito princípios do artigo "Software Design Principles Every Programmer
Should Know" (SOLID, DRY, KISS e YAGNI), e como cada um vale neste projeto.
Toda mudança passa por esta lista.

## SOLID

**S — Responsabilidade única.** Uma classe tem um motivo para mudar.
- A conta da pontuação (`BenchScore`), a medição (`Benchmark3D`) e o
  relatório (`BenchReport`) ficam em classes separadas. Mudar a fórmula não
  mexe na medição, e mudar o relatório não mexe em nenhuma das duas.
- A otimização: `Optimizer` orquestra, `Tuner` busca o clock, `GpuBackend`
  fala com a placa e `OptimizationReport` grava.
- O `App` é dividido por assunto: abertura e eventos (`App.xaml.cs`),
  atualização (`App.Update.cs`) e testes (`App.Tests.cs`). A janela também é
  dividida, uma parte por aba (`MainWindow.<Aba>.cs`).
- Um arquivo por classe pública. Acima de ~500 linhas, separe: em classes
  menores ou, quando é uma classe só, em partes por assunto (`partial`), como
  `Diagnostics.Checks.cs`, `Optimizer.Decisions.cs`, `ShellMac.Menus.cs` e
  `DockJanela.Lugar.cs`.
- A Aparência (o MacShell) segue a mesma regra: pastas `Inicio`, `Config`,
  `Dados`, `Sistema` e `Interface`, um arquivo por classe.

**O — Aberto para extensão, fechado para modificação.**
- Os critérios de nota de um tipo de perfil ficam num `case` só de
  `ProfileGoals.Evaluate`. Um perfil novo é um `case` a mais, sem mexer nos
  outros nem na tela, que só mostra a lista de critérios.
- Uma verificação nova do diagnóstico é uma linha a mais em
  `Diagnostics.Plan()`.

**L — Substituição de Liskov.** Quem implementa uma interface cumpre o
mesmo contrato.
- `ITuneBackend` tem a placa de verdade (`GpuBackend`) e a falsa dos testes
  (`FakeGpu`): as duas respondem do mesmo jeito, inclusive nos erros.
- `Render3D` em software (WARP) roda as mesmas cenas que na NVIDIA. É assim
  que o teste automático confere o 3D sem placa.

**I — Interfaces pequenas.** Cada interface pede só o que quem a usa precisa
(`ITuneBackend` para a busca de clock, `ICpuBackend` para a curva da CPU). Não
existe uma interface "hardware" com tudo. O limite do administrador também é
dividido: `IAcpiPort` (BIOS), `IGpuClockWriter` (clocks) e `ISystemWriter`
(planos e serviços); o agente implementa as três (ver `Elevation`).

**D — Depender de abstrações.** A lógica que decide (a busca de clock, a
curva da CPU, as notas) recebe o hardware por interface ou por funções, e
por isso é testada sem notebook. O código que só fala com o hardware
(`AsusAcpi`, `Nvml`) fica na pasta `Hardware`.

## DRY — cada coisa num lugar só

- Formato e gravação dos relatórios: `Reports` (nome da pasta, datas,
  relatorio.json/.txt e o último de cada tipo).
- Recuo de clock depois de uma confirmação reprovada: `Tuner.StepDown`,
  usado na confirmação CUDA e na 3D.
- Nome do perfil com "(fábrica)": `ProfileNames.Label`.
- "Já tem um teste rodando?": `App.TestRunning`.
- Limites de segurança (offsets, temperaturas, margens): só em `Limits` e
  nas constantes nomeadas de cada classe. Nenhum número mágico repetido.
- Chamadas do Windows da Aparência: em `Native` (as de uma classe só podem
  ficar nela). Borda do Windows 11: `JanelaUtil.BordaDoWindows11`. Miniatura
  do Explorador: `Icones.Miniatura`, usada também pela galeria de papéis.

## KISS — o mais simples que resolve

- Arquivos JSON e texto, sem banco de dados. Funções estáticas quando não há
  estado.
- Uma regra simples e explicada no relatório vale mais que uma "esperta" sem
  explicação. Por exemplo: "mínimo 33 ms" em vez de uma fórmula.
- Nomes em português, iguais aos da tela e do relatório.

## YAGNI — só o que é preciso agora

- Por enquanto o PerfilCerto é só para o ASUS TUF F16 FX608JHR. Não existe
  camada para outras marcas: ela entra quando for compartilhar o programa.
- Código sem uso é apagado. O que só a versão Python faz (editor do Manual)
  não é copiado antes de ser pedido.
- O build avisa o que sobrou sem uso (usings, membros privados, parâmetros e
  atribuições): regras no `.editorconfig`, ligadas pelo `Directory.Build.props`.
  O CI tem que sair sem esses avisos.
- Modos de teste (como os do papel animado) saem quando o teste acaba: fica só
  o jeito que funcionou.

## Antes de publicar

1. Cada classe nova ou alterada tem uma responsabilidade só (S).
2. Nada copiado e colado: se aparece pela segunda vez, vira função (DRY).
3. Existe um jeito mais simples? (KISS)
4. Tudo o que entrou é usado agora? (YAGNI)
5. A regra nova tem teste no `PerfilCerto.Tests`, e o CI passa.
6. Os limites do fabricante continuam respeitados: nada de BIOS, voltagem ou
   limite de potência, e as ventoinhas nunca abaixo do Silencioso de fábrica.

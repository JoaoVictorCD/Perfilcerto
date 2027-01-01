# Personalização

[← Voltar ao início](../README.md)

A aba tem oito partes. Só a que está aberta lê o que precisa.

## Recursos

Um cartão para cada função que se instala, com busca e filtros (todos, instalados, área de trabalho e jogos):

| Recurso | O que é | Opções em |
|---|---|---|
| Barra e dock | Barra superior, dock e busca com Alt+Espaço, no lugar da barra de tarefas | Estilo Mac |
| Widgets de desempenho | Processador, memória, placa de vídeo, disco e rede na área de trabalho | Estilo Mac |
| Papel de parede animado | Um vídeo em loop atrás dos ícones; a que mais usa memória | Papel de parede (na bateria: Estilo Mac) |
| Tela do jogo | FPS, temperaturas e o que está limitando, num canto do jogo | Jogo |

- **Instalar** não baixa nada: o código já vem no `.exe`.
- **Desinstalar** fecha a função e guarda as suas escolhas. Na barra, a barra de tarefas do Windows volta. No papel
  animado, pergunta se as cópias dos vídeos vão para a Lixeira.
- A **Barra e dock** pede a barra de tarefas do Windows na parte superior da tela. Fora do topo, um aviso mostra como
  mudar antes de ativar, porque podem sobrar espaços vazios nos programas maximizados. O programa nunca muda a posição.
- **Opções** abre a parte da aba onde ficam as escolhas daquela função.

## Aparência

Vale na hora, sem reabrir o programa.

| Visual | Como é |
|---|---|
| Grafite | Escuro, ciano, cantos suaves |
| Terminal | Preto, verde, fonte de terminal, cantos retos |
| Papel | Claro, azul, cantos redondos |
| Vidro claro e Vidro escuro | Inspirados no macOS |

Também dá para usar espaçamento compacto e texto maior. As fontes vão dentro do `.exe`.

## Estilo Mac

É o **MacShell**: a barra, os widgets e o papel animado, instalados em Recursos (0,18 MB no `.exe`, medido em
25/12/2026). Aqui ficam as opções.

- Sem nenhuma instalada, nenhum processo do MacShell fica aberto. A aba mostra a memória em uso agora.
- Roda num processo separado e sem administrador. Se a barra travar, os perfis não são afetados.
- As opções são de tema, fundo da barra (transparente ou cor sólida), tamanho dos ícones, bateria, tecla Windows e dock.
- Quem usava o `MacShell.exe` separado pode usar "Passar para o PerfilCerto", com as mesmas
  configurações, e desfazer com "Voltar para o MacShell.exe".
- O dock que se esconde não reserva espaço na tela; é o padrão, na opção "Esconder o dock com janela maximizada ou
  encaixada". Com ela desligada, o espaço embaixo fica reservado e os vazios ao lado do dock continuam. Cada mudança nesse espaço fazia o Windows parar
  todas as janelas por uns 0,65 s (medido em 24/12/2026).
- Os widgets de desempenho param com um programa maximizado na tela deles e voltam em até 4 segundos.

## Papel de parede

- **Imagem:** troca a área de trabalho e a tela de bloqueio, com "voltar ao anterior".
- **Vídeo:** um vídeo em loop, sem som, atrás dos ícones de todas as telas.
  Com a barra superior em cor sólida, ele começa logo abaixo dela; com a barra transparente, passa por trás.
- **Galeria:** lê a pasta que você escolher e mostra miniaturas. Um clique aplica.

Um tocador só serve todas as telas. Com duas telas e um vídeo de 2560x1440, ele ocupa uns 430 MB (medido em
25/12/2026; antes, com um tocador por tela, 860 MB). Mesmo assim, ele sai do caminho sozinho:

| Situação | O que acontece |
|---|---|
| Jogo aberto | O vídeo fecha, devolve a memória e volta depois |
| Todas as telas cobertas por 3 minutos | O vídeo fecha e volta quando uma aparece |
| Janela maximizada em todas as telas | Pausa; se uma tela mostrar a área de trabalho, continua |
| Tela cheia em todas as telas; ou bloqueada ou apagada | Pausa |
| Perfil Economia ou teste do PerfilCerto | Pausa |
| Na bateria | Pausa, se você escolher |

Contam como jogo os que o Windows reconhece e qualquer programa das pastas da Steam, Epic e Ubisoft.

## Windows

Ajustes aplicados e desfeitos um por um: tema escuro, transparência, barra do Windows oculta, tela de
bloqueio direto na senha e sem notícias, agendamento de GPU, Modo de Jogo, inicialização sem espera,
menus rápidos, sem Widgets, busca sem web, sem sugestões e Windows Update sem trocar drivers.

O último usa a política oficial da Microsoft que tira só os drivers das atualizações: as correções de
segurança do próprio Windows continuam chegando. Vem desligado. Com ele, atualizar os drivers fica com você.
Ele continua valendo se você remover o PerfilCerto: clique em Desfazer antes.

O valor de antes fica guardado no `backup.json` do MacShell.

## Luzes

Mostra os aparelhos com luz que o Windows 11 encontrou (teclado, mouse e outros), se a Iluminação Dinâmica
está ligada em cada um e o brilho. O botão abre a tela do Windows, onde a cor e o efeito são escolhidos.

O PerfilCerto **só lê**: não muda a luz de nenhum aparelho. O estado é o que o Windows tem anotado; se outro
programa também controla a luz (Armoury Crate, G HUB), ela pode estar diferente. Precisa do Windows 11 22H2.

Se um mouse com fio não obedecer ao Windows, tire o cabo USB, espere 10 segundos e ligue de novo. Resolveu num
Logitech G502 HERO em 28/12/2026.

## Jogo

A **tela do jogo** mostra, num canto e por cima do jogo, o uso, a temperatura, o consumo e o clock da placa e do
processador, as memórias, o FPS, o 1% mais lento, um gráfico do tempo de cada quadro e o que está limitando. Vem
desligada. **Ctrl+Shift+F10** mostra ou esconde, em qualquer programa.

- É uma janela comum por cima: nada entra no jogo, e o clique passa por ela.
- Aparece sozinha com um jogo reconhecido (os mesmos do papel de parede animado) na frente, e só mede enquanto
  está visível.
- Se não aparecer, use "janela sem borda" no jogo: em tela cheia exclusiva, outra janela não fica por cima.
- O FPS vem dos avisos do próprio Windows e vale para DirectX 9 a 12. Em outros jogos, fica "sem dado".
- Com geração de quadros (DLSS), o FPS inclui os quadros gerados, e o 1% mais lento deixa de ser confiável.
- **Limite:** calor e energia da placa vêm do driver da NVIDIA. O que aparece com "provável" é dedução.

Nenhuma empresa de anti-trapaça garante que programas assim são aceitos. Em jogos on-line, confira as regras antes.

## ASUS

Desativa só os serviços de telemetria, propaganda e atualização de aplicativos: análise e diagnóstico
do MyASUS, Software Manager, Live Update, verificador de atualizações, ASUS Link e ASUS Switch. O tipo
de inicialização de antes fica guardado, para reativar como estava.

**Nunca entram na lista:** ASUS Optimization (teclas Fn), AsusAppService, Armoury Crate e os drivers da BIOS.

Instalar um driver da ASUS pode ligar esses serviços de novo. Se acontecer, é só desativar outra vez.

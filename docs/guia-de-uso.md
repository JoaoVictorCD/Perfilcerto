# Guia de uso

[← Voltar ao início](../README.md)

## Instalar

1. Baixe o [PerfilCerto-v1.exe](https://github.com/JoaoVictorCD/Perfilcerto/releases/latest/download/PerfilCerto-v1.exe).
   O link traz sempre a versão mais recente. É um arquivo só, com cerca de 200 MB: o .NET já vem dentro.
2. Se quiser conferir o arquivo, baixe também o `.sha256.txt`, em
   [Releases](https://github.com/JoaoVictorCD/Perfilcerto/releases/latest), e compare com o resultado deste comando
   no PowerShell:

   ```powershell
   Get-FileHash .\PerfilCerto-v1.exe -Algorithm SHA256
   ```

3. Guarde o `.exe` numa pasta dentro de **Arquivos de Programas**. O motivo está em
   [Segurança](seguranca.md#programa-protegido).
4. Se você usa a versão antiga em Python, saia dela pelo menu do ícone. As duas não rodam juntas.
5. Abra o programa. O `.exe` não tem assinatura digital, então o SmartScreen pode avisar: clique em
   "Mais informações" e "Executar assim mesmo".
6. O Windows pede administrador **uma vez**, para instalar o agente. A janela roda sem administrador.

## Primeiros passos

1. Rode o **Diagnóstico** para ver se tudo responde.
2. Em **Perfis**, escolha entre os perfis de fábrica da ASUS e os do PerfilCerto.
3. No modelo testado, ligue na tomada, feche os jogos e rode **Otimizar**: uns 30 minutos na opção
   rápida e 50 na completa. Se o notebook travar no meio, abra o programa de novo: ele continua de onde
   parou.

## As abas

### Monitor

- Mostra CPU, placa NVIDIA, ventoinhas, RAM e memória de vídeo, com gráficos dos últimos 2 minutos.
- A temperatura fica laranja (CPU 85 °C, placa 80 °C) e vermelha (CPU 95 °C, placa 87 °C). É só aviso.
- Lê os sensores a cada segundo. Em outra aba, ou com a janela minimizada, lê a cada 4 segundos.
- Com a placa NVIDIA dormindo, não pergunta nada que a acorde: o clock aparece como "parada" e o
  consumo, como "—".

### Perfis

- **Economia**, **Equilibrado**, **Desempenho** e **Manual**. O Manual só aparece quando já está
  configurado; por enquanto, ele só é editado na versão 0.5 em Python.
- A chave no topo alterna entre os **perfis do PerfilCerto** e os **perfis de fábrica (ASUS)**.
- O perfil também troca pelo botão do cabeçalho e pelo ícone perto do relógio.
- O Economia pode desligar a placa dedicada (modo Eco).
- O Equilibrado usa curvas de ventoinha próprias, entre a Silenciosa e a Turbo de fábrica.

### Otimizar e Pontuação

Veja [Otimização e pontuação](otimizacao-e-pontuacao.md).

### Diagnóstico

São 27 verificações em uns 15 segundos, com 8 segundos de carga na CPU. Falhas e avisos vêm primeiro.
Com a placa desligada no modo Eco, a parte dela não é testada e vale o resultado anterior.

**Criar relatório para enviar** junta num `.txt` o modelo do computador, o diagnóstico e o fim dos
registros, sem o nome do usuário, o do computador e números de série. O arquivo fica no PC, e quem envia é você.

### Bateria

- Mostra a carga e a saúde (capacidade atual comparada com a de fábrica).
- Limita a carga em 60, 80 ou 100%, os mesmos valores do MyASUS, com a opção "Carregar até 100% uma vez".
- O limite é aplicado de novo ao abrir, ao acordar, ao ligar ou tirar da tomada e ao desligar o Windows.

**Ao sair da tomada** (desligado de início): troca sozinho para o Economia e volta ao perfil de antes quando
a tomada é ligada. Se você escolher outro perfil na bateria, vale a sua escolha. Durante um teste, a troca
espera ele terminar. Se você nunca mexeu nessa opção, um aviso a apresenta uma única vez, na bateria; clicar
nele abre esta aba.

### Drivers

- A placa NVIDIA é comparada com o site da NVIDIA. O resto e a BIOS, com a página de suporte da ASUS.
- "Atualizar tudo" primeiro garante um ponto de restauração do Windows. Se já houver um das últimas
  24 horas, vale ele, porque o Windows não cria outro.
- Se o ponto de restauração falhar, o programa explica o motivo e pergunta se você quer continuar.
- Os drivers são instalados em ordem, com os instaladores oficiais. A **BIOS nunca entra**: ela é
  baixada e atualizada à mão.
- O que não dá para comparar aparece explicado: "sem essa peça", "pela loja" ou "não instalado".

### Personalização

Veja [Personalização](personalizacao.md).

### Sobre

- **Atualização:** o programa procura versões novas sozinho, mas só baixa quando você clica em
  **Atualizar**. Ele confere o SHA-256 e reabre na versão nova.
- **Iniciar com o Windows:** abre no ícone perto do relógio e aplica o último perfil.

## Atalhos

| Atalho | O que faz |
|---|---|
| Ctrl+1 a Ctrl+9 | Abre as abas, na ordem do menu |
| Alt+Espaço | Abre a busca da barra do Mac, se ela estiver ligada |

Fechar ou minimizar a janela deixa o programa no ícone. Para encerrar, use **Sair** no menu do ícone.

De 2 a 3 minutos depois de fechada, o programa se reabre só com o ícone, para devolver a memória da janela. O
ícone some por um instante, e o perfil e as ventoinhas não mudam. Ele espera se houver uma troca de perfil ou
um aviso recente. A memória continua em uso nestes casos:

- a janela foi fechada durante um teste ou uma instalação: ela fica guardada com o resultado, até você abri-la e fechá-la de novo;
- a janela foi minimizada com a barra do Mac aberta, porque ela continua no dock;
- o programa está aberto como administrador;
- a placa de vídeo não responde ou o limite de carga foi recusado.

## Se algo der errado

| Problema | O que fazer |
|---|---|
| Um perfil do PerfilCerto deixou o notebook instável | Volte para os perfis de fábrica (ASUS) |
| A placa NVIDIA não responde depois do modo Eco | Use "Reiniciar placa", na aba Monitor |
| Aviso "A placa de vídeo travou" | Salve tudo e reinicie o Windows antes de guardar o notebook: ela pode continuar ligada, gastando bateria e esquentando |
| O notebook hibernou ao fechar a tampa | Acontece com a placa NVIDIA travada, na bateria ou na tomada, se fechar a tampa estiver configurado para suspender. Na tomada com outro monitor em uso, só hiberna quando você tirar o carregador ou o monitor. O PerfilCerto não muda essa configuração |
| Aviso de que a placa NVIDIA não responde e insistir pode prender o Windows | Não feche a tampa: salve tudo e use Reiniciar. Desligar pode não bastar, por causa da Inicialização Rápida do Windows. Se o reinício passar de 5 minutos, segure o botão de ligar até o notebook apagar. O PerfilCerto não mexe mais nela até o Windows reiniciar |
| O perfil não trocou com a tampa fechada | Com o notebook para dormir, o PerfilCerto não desliga nem religa a placa: a troca automática termina até um minuto depois de abrir a tampa. Se a troca já tinha começado, não dá para pará-la: depois de tirar o carregador, espere uns 20 segundos antes de fechar a tampa |
| Programas da ASUS ou o G-Helper mudam o modo sozinhos | Feche o outro programa: os dois mexem nos mesmos ajustes |
| Quer entender o que aconteceu | Veja o `perfilcerto.log` e o `agente.log` em `%LOCALAPPDATA%\PerfilCerto` |

Para relatar um problema, abra uma [issue](https://github.com/JoaoVictorCD/Perfilcerto/issues) com o
modelo do notebook, a versão do programa e o que aconteceu. Leia os registros antes de colar: eles
podem mostrar nomes de pastas e de programas do seu PC.

## Desinstalar

1. Volte para os perfis de fábrica, ligue a placa dedicada se ela estiver desligada e ajuste o limite de
   carga como preferir.
2. Em **Personalização**, desfaça o que tiver mudado no Windows e nos serviços da ASUS e desligue a
   barra do Mac.
3. Em **Sobre**, desligue o "Iniciar com o Windows".
4. Clique em **Sair** no menu do ícone.
5. No Agendador de Tarefas do Windows, apague a tarefa **PerfilCerto agente**.
6. Apague o `.exe`. Para apagar também perfis e relatórios, apague a pasta `%LOCALAPPDATA%\PerfilCerto`.
   As configurações da barra ficam em `%LOCALAPPDATA%\MacShell`.

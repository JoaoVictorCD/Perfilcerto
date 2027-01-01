# Segurança e limites

[← Voltar ao início](../README.md)

## O que o programa nunca faz

- Não muda voltagem, potência máxima nem limite de temperatura.
- Não deixa a ventoinha abaixo da curva Silenciosa de fábrica.
- Não atualiza a BIOS sozinho.
- Não baixa atualização sem você clicar em **Atualizar**.
- Não instala driver de fora dos sites oficiais da ASUS e da NVIDIA.

## A trava por modelo

Só o ASUS TUF F16 FX608JHR recebe tudo. Outros notebooks ASUS têm os perfis de fábrica e o limite de
carga, que são comandos padrão da ASUS. Em outras marcas e em PC de mesa, o programa só lê sensores e roda
o diagnóstico. O aviso aparece no topo da janela.

Com placa-mãe ASUS, o PC de mesa também faz a pontuação, que mede o computador como ele está: não troca de
perfil nem mexe em BIOS, ventoinhas ou clocks.

A otimização, a pontuação e o teste de estresse **só rodam na placa NVIDIA se der para ler a temperatura dela**.
Se a leitura sumir no meio, o teste para em cerca de 3 segundos. Fora dos notebooks ASUS, pontuação e estresse
não rodam em outra placa, porque o programa só lê a temperatura das NVIDIA. Num notebook ASUS no modo Eco, eles
medem a placa integrada, sem essa exigência.
O calor do processador não para o teste: nele vale a proteção da própria peça.

## A janela e o agente

A janela roda **sem administrador**. O que exige administrador fica com o **agente**: o mesmo `.exe`,
aberto com `--agente` pela tarefa agendada "PerfilCerto agente".

O agente:

- só atende o próprio PerfilCerto, por um canal que só o seu usuário do Windows abre;
- só aceita uma lista fechada de pedidos, com os mesmos limites do programa;
- faz os ajustes da BIOS da ASUS, dos clocks, dos planos de energia e dos serviços, o ponto de
  restauração e a troca do `.exe` na atualização;
- conta os quadros de um jogo para a tela do jogo, se você a ligar: recebe só o número do programa, lê os
  avisos do Windows, não toca no jogo e para sozinho 10 a 20 segundos depois do último pedido;
- escreve o que faz em `agente.log` e fecha quando você clica em **Sair**.

Se o agente não puder ser instalado, o programa abre inteiro como administrador.

## Programa protegido

Com o `.exe` em Arquivos de Programas, só administradores podem trocá-lo. Isso importa porque o agente
roda esse mesmo arquivo como administrador. **Numa pasta comum, como Downloads, essa proteção não
existe.**

O programa não extrai nada em `%TEMP%\.net`. As DLLs da janela ficam em
`%LOCALAPPDATA%\PerfilCerto\nativo`, e o agente não usa nenhuma delas.

## Internet

| Endereço | Para quê |
|---|---|
| github.com | Procurar e baixar versões novas |
| asus.com | Comparar e baixar drivers |
| nvidia.com e geforce.com | Comparar e baixar o driver da placa |

A busca da barra do Mac pode abrir uma pesquisa do Google no navegador. O PerfilCerto não envia os seus
relatórios nem os registros para lugar nenhum.

## Seus dados

| Pasta | O que tem |
|---|---|
| `%LOCALAPPDATA%\PerfilCerto` | Configurações, perfis, relatórios e registros |
| `%LOCALAPPDATA%\MacShell` | Configurações e registro da barra do Mac |

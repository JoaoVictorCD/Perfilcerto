# Otimização e pontuação

[← Voltar ao início](../README.md)

Funcionam só no modelo testado.

## Otimização da placa de vídeo

Procura o maior aumento de clock que continua estável, com um teste CUDA:

1. **Busca larga:** núcleo de 30 em 30 MHz, até +300, e memória de 100 em 100 MHz, até +1000.
2. **Refino:** na primeira falha, procura entre o último valor aprovado e o reprovado, até passos de
   15 MHz no núcleo e de 25 MHz na memória.
3. **Margem:** recua 2 passos finos, ou 1 se chegou ao teto sem falhar. A memória nunca passa do ponto de
   maior banda, porque acima dele ela já corrige erros.
4. **Confirmação longa:** se falhar, recua um passo fino por vez.
5. **Eficiência:** testa 7 limites de clock para montar o Economia e o Equilibrado.

Se o notebook travar, o programa continua de onde parou (`checkpoint.json`), sem repetir o valor que travou: nos
testes depois da busca, núcleo e memória recuam pelo menos um passo fino cada.

Os perfis só mudam se tudo terminar. Se a placa esquentar demais, falhar no clock de fábrica ou num dos testes
finais, ou deixar de informar a temperatura, a otimização para e eles ficam como estavam. A exceção é o calor na
curva da CPU: aí o Equilibrado só deixa de usar o modo Silencioso.

Depois vem a **curva da CPU**: compara os modos Equilibrado e Silencioso da ASUS para decidir o do
perfil Equilibrado. O botão "Só a curva da CPU" refaz só essa parte, em uns 3 a 8 minutos.

## Ventoinhas do Equilibrado

No Silencioso de fábrica, a placa chegava a 87 °C no teste de estresse e perdia 14% de desempenho. Por
isso o Equilibrado tem curvas próprias, sempre acima da Silenciosa e abaixo da Turbo de fábrica.

| Temperatura da placa | Ventoinha |
|---|---|
| Até uns 70 °C | Nível do Silencioso |
| 73 °C | 52% |
| 81 °C | 82% |
| 85 °C | 95% |

As curvas são gravadas de novo ao acordar e ao ligar ou tirar da tomada, porque a BIOS pode voltar às de
fábrica.

## Pontuação 3D

É um teste próprio no estilo do 3DMark Time Spy, em Direct3D 11 a 2560x1440, fora da tela. Os pontos
**não são comparáveis** com os do 3DMark.

| Teste | O que mede |
|---|---|
| Tarefa leve | 60 FPS a 1280x720 na placa integrada e uma conta curta da CPU |
| Gráfico 1 | Geometria: 131 mil cubos e 16 luzes |
| Gráfico 2 | Sombreamento: ray marching com sombras, oclusão e reflexo |
| CPU | Processador |

- **Pontos gráficos:** 40 × a média harmônica do FPS dos dois testes gráficos.
- **Pontos finais:** média harmônica ponderada, com 85% dos gráficos e 15% da CPU.
- **Empate técnico:** diferença menor que a margem de erro, ou que 2%.
- **Ordem:** alterna os perfis do PerfilCerto e os de fábrica. A completa faz ida e volta.
- **Espera:** depois de cada troca, 10 s e o tempo de esfriar (placa a 60 °C e CPU a 70 °C, no máximo
  1 minuto na rápida e 2 na completa).
- **Calor:** o teste para 2 °C antes do limite de desaceleração da NVIDIA. Essa passada fica de fora,
  com aviso.

### Em PC de mesa com placa-mãe ASUS

Ainda não foi testado num PC de mesa.

- Mede só o **perfil atual**, sem trocar nada. A completa mede duas vezes.
- **Só roda com placa NVIDIA**, a única de que o programa lê a temperatura. Sem a leitura, o teste não começa;
  se ela sumir no meio, ele para.
- Não dá nota por objetivo nem aponta vencedor, porque não há com o que comparar.
- O calor do processador não para o teste.
- Com duas placas NVIDIA, a temperatura e o consumo lidos podem ser os da outra placa.

## Notas por objetivo

Cada perfil recebe de 0 a 100 pelo que promete. O de fábrica com o mesmo nome segue os mesmos critérios,
e cada critério é comparado com o melhor valor da rodada.

| Perfil | Mínimo | Pesos |
|---|---|---|
| Economia | 60 FPS na tarefa leve (95% dos quadros) e resposta da CPU em até 33 ms | Consumo na tarefa leve 60%, consumo em carga 20%, tempo de resposta 20% |
| Equilibrado | 85% da maior pontuação | Eficiência 45%, pontuação 35%, consumo na tarefa leve 10%, temperatura da placa 10% |
| Desempenho | Nenhuma passada parada pelo calor | Pontuação 65%, 1% mais lentos 20%, folga de temperatura 15% |

85 ou mais é "atingiu", de 65 a 84 é "parcial" e menos de 65 é "abaixo".

## Teste de estresse

São 20 voltas de 15 segundos no perfil ativo. Passa se a pior volta ficar em 97% ou mais da melhor. A cada
2 segundos, um quadro fixo é conferido pixel a pixel: diferença significa clock instável. A mesma cena
confirma o resultado da otimização antes de gravar os perfis.

Como a pontuação, só roda na placa NVIDIA se der para ler a temperatura dela. Fora dos notebooks ASUS, não roda
em outra placa.

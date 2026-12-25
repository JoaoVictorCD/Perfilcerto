# PerfilCerto 1.0 (C#)

O código da versão atual: C#, .NET 10 e WPF, num `.exe` só.

> [!WARNING]
> **Testado só no ASUS TUF Gaming F16 (FX608JHR)**: i5-14450HX, RTX 5050 Laptop, BIOS FX608JHR.312.
> O programa grava na BIOS da ASUS e mexe nos clocks da placa de vídeo. Em outro modelo, os mesmos
> comandos podem significar outra coisa.
> Versão de teste (alpha), **sem garantia: use por sua conta e risco**.

## Documentação

| Assunto | Onde |
|---|---|
| Instalar e usar | [Guia de uso](../../docs/guia-de-uso.md) |
| Visuais, barra do Mac e papel de parede | [Personalização](../../docs/personalizacao.md) |
| Limites, agente e dados | [Segurança e limites](../../docs/seguranca.md) |
| Clocks, ventoinhas e notas | [Otimização e pontuação](../../docs/otimizacao-e-pontuacao.md) |
| Código, compilação e publicação | [Arquitetura](../../docs/arquitetura.md) |
| Regras de código | [PRINCIPIOS.md](PRINCIPIOS.md) |
| Ler os dados do PerfilCerto em outro programa | [CANAL-DE-ESTADO.md](CANAL-DE-ESTADO.md) |

## Compilar

Com o SDK do .NET 10, nesta pasta:

```powershell
dotnet test tests/PerfilCerto.Tests
```

```powershell
dotnet publish src/PerfilCerto -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

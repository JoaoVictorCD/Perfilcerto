# Canal de estado do PerfilCerto (versão 1)

Para outros programas do mesmo usuário (como o MacShell) usarem o que o PerfilCerto já mede,
em vez de medir de novo.

## Como ler

- Pipe nomeado: `\\.\pipe\PerfilCerto.estado.<SID do usuário>`
  (o SID é o do usuário do Windows, por exemplo `S-1-5-21-...-1001`; em C#:
  `WindowsIdentity.GetCurrent().User.Value`).
- Abra só para leitura (`PipeDirection.In`). É mão única: o PerfilCerto não lê nada do pipe.
  Só o próprio usuário consegue abrir; nada pela rede.
- Cada mensagem é uma linha JSON em UTF-8. Ao conectar, chega a última mensagem na hora; depois,
  uma a cada 2 s e outra na hora em cada troca de perfil.
- Se o pipe não existir (PerfilCerto fechado) ou cair, volte a medir sozinho e tente conectar de
  novo de vez em quando (por exemplo, a cada 10 s).
- Ignore campos que não conhecer: versões novas só acrescentam campos. Se `v` for maior que 1,
  os campos daqui continuam com o mesmo significado.

## Mensagem

```json
{
  "v": 1,
  "programa": "PerfilCerto",
  "versao": "1.0.0-alpha.40",
  "hora": "2026-12-21T10:00:00",
  "perfil": "equilibrado",
  "perfil_nome": "Equilibrado",
  "fonte": "perfilcerto",
  "trocando_para": null,
  "teste": null,
  "energia": { "tomada": true, "bateria": 80, "carregando": false, "limite": 80 },
  "cpu": { "temp": 60, "uso": 15.2, "mhz": 2057, "w": 12.2 },
  "gpu": { "estado": "ligada", "temp": 53, "uso": 1, "mhz": 510, "w": 5.9, "vram_mb": 300, "vram_total_mb": 8192 },
  "ventoinhas": { "cpu": 2400, "gpu": 2500 },
  "ram": { "usada_mb": 10600, "total_mb": 15900 }
}
```

| Campo | Significado |
|---|---|
| `perfil` | `economia`, `equilibrado`, `desempenho`, `manual` ou `null` (nenhum aplicado ainda) |
| `perfil_nome` | Nome para mostrar; perfis da ASUS vêm com "(fábrica)" |
| `fonte` | `perfilcerto` (perfis medidos) ou `fabrica` (perfis de fábrica da ASUS) |
| `trocando_para` | Perfil sendo aplicado agora, ou `null`. Uma troca para ou do Economia liga ou desliga a placa NVIDIA, e os monitores podem se reorganizar: bom momento para esperar. |
| `teste` | `otimizacao`, `pontuacao`, `diagnostico`, `atualizando` ou `null`. Durante um teste, a placa fica em carga total: pause animações. |
| `energia.tomada` | `true` ligado na tomada |
| `energia.bateria` | 0 a 100, ou `null` sem bateria |
| `energia.limite` | Limite de carga configurado (%), ou `null` |
| `cpu.temp` | °C (sensor da BIOS da ASUS) |
| `cpu.uso`, `cpu.mhz`, `cpu.w` | % de uso, clock médio e consumo do processador |
| `gpu.estado` | `ligada`, `desligada` (modo Eco: placa NVIDIA desligada de verdade), `sem-leitura` (ligada, mas o driver não respondeu) ou `desconhecida` |
| `gpu.temp`, `gpu.uso`, `gpu.mhz`, `gpu.w` | Da placa NVIDIA; `null` quando desligada ou quando o driver não respondeu. Com a placa dormindo (ligada, sem uso), `uso` e `mhz` são 0 e `w` é `null`: o PerfilCerto não pergunta à placa, para não acordá-la. Se mesmo assim uma leitura demorar, o valor dela se repete por até 20 s. Só a NVIDIA: a placa da Intel não entra aqui. |
| `gpu.vram_mb`, `gpu.vram_total_mb` | Memória de vídeo da NVIDIA |
| `ventoinhas.cpu`, `ventoinhas.gpu` | RPM (lidas a cada 3 s) |
| `ram.usada_mb`, `ram.total_mb` | Memória do sistema |

Qualquer campo numérico pode vir `null` quando o PerfilCerto não tem a leitura naquele momento.

## Sugestão de uso (MacShell)

- `perfil == "economia"` ou `energia.tomada == false`: desligar animações e deixar widgets mais lentos.
- `teste != null` ou `trocando_para != null`: pausar o que for pesado; depois de uma troca, esperar os monitores assentarem.
- Widget de GPU: usar `gpu.estado` em vez de estimar pela VRAM.
- Disco e rede não estão no canal: continue medindo esses.

"""Curvas de ventoinha do perfil Manual (v0.5, notebooks ASUS).

Cada curva tem 8 pontos: (temperatura em °C, velocidade em %). É o mesmo
formato do Armoury Crate e do G-Helper. A curva gravada vale para o modo da
ASUS que estiver ativo; trocar de modo faz a BIOS voltar à curva de fábrica.

Regra de segurança: a curva do usuário nunca fica abaixo da curva de FÁBRICA
do modo Silencioso (a mais quieta que a ASUS permite neste notebook). Um ponto
abaixo dela é levantado automaticamente, e a interface mostra o piso.

As curvas de fábrica dos três modos são lidas da BIOS uma vez, antes de o
PerfilCerto gravar qualquer curva, e guardadas no config.json. Elas servem de
piso e para voltar ao normal: ao sair do perfil Manual, a curva de fábrica do
novo modo é gravada de volta (além da troca de modo), para não sobrar curva
personalizada esquecida no controlador do notebook.
"""

from __future__ import annotations

Curve = list[tuple[int, int]]

FANS = ("cpu", "gpu")
MODES = (0, 1, 2)            # Equilibrado, Turbo, Silencioso (valores da BIOS)
MODE_SILENT = 2
MIN_TEMP, MAX_TEMP = 20, 110


def interpolate(curve: Curve, temp: float) -> float:
    """Velocidade da curva numa temperatura (linear entre os pontos)."""
    if temp <= curve[0][0]:
        return curve[0][1]
    for (t0, v0), (t1, v1) in zip(curve, curve[1:]):
        if temp <= t1:
            return v0 + (v1 - v0) * (temp - t0) / (t1 - t0)
    return curve[-1][1]


def validate(points, floor: Curve | None) -> tuple[Curve, list[str]]:
    """Confere e corrige uma curva do usuário. Devolve (curva, avisos).

    Levanta ValueError se a curva não puder ser usada (formato errado).
    """
    try:
        pts = [(int(round(float(t))), int(round(float(v)))) for t, v in points]
    except (TypeError, ValueError):
        raise ValueError("Cada ponto precisa de temperatura e velocidade em números.")
    if len(pts) != 8:
        raise ValueError("A curva precisa de 8 pontos.")
    notes: list[str] = []
    prev = MIN_TEMP - 1
    out: Curve = []
    for t, v in pts:
        if not MIN_TEMP <= t <= MAX_TEMP:
            raise ValueError(f"Temperatura {t} °C fora da faixa ({MIN_TEMP} a {MAX_TEMP} °C).")
        if t < prev:
            raise ValueError("As temperaturas não podem diminuir de um ponto para o outro.")
        prev = t
        v = max(0, min(100, v))
        if floor:
            minimum = int(-(-interpolate(floor, t) // 1))       # arredonda para cima
            if v < minimum:
                notes.append(f"{t} °C: {v}% subiu para {minimum}% (mínimo do Silencioso de fábrica)")
                v = minimum
        out.append((t, v))
    if out[-1][0] <= out[0][0]:
        raise ValueError("A última temperatura precisa ser maior que a primeira.")
    # a velocidade não pode cair quando a temperatura sobe
    for i in range(1, 8):
        if out[i][1] < out[i - 1][1]:
            notes.append(f"{out[i][0]} °C: subiu para {out[i - 1][1]}% (a curva não pode descer)")
            out[i] = (out[i][0], out[i - 1][1])
    return out, notes


def factory_curves(asus, cfg: dict) -> dict | None:
    """Curvas de fábrica {modo: {"cpu": curva, "gpu": curva}} (lidas uma vez e guardadas)."""
    saved = cfg.get("curvas_fabrica")
    if saved:
        return {int(m): {f: [tuple(p) for p in c] for f, c in fans.items()} for m, fans in saved.items()}
    if asus is None or cfg.get("curva_ventoinha_aplicada"):
        return None          # não dá para ler a de fábrica com uma curva nossa gravada
    out: dict = {}
    try:
        for mode in MODES:
            out[mode] = {}
            for fan in FANS:
                curve = asus.fan_curve(fan, mode)
                if curve is None:
                    return None
                out[mode][fan] = curve
    except Exception:
        return None
    return out


def floor_for(factory: dict | None, fan: str) -> Curve | None:
    if not factory or MODE_SILENT not in factory:
        return None
    return factory[MODE_SILENT].get(fan)

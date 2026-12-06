"""Teste de estresse da GPU usando a API de driver do CUDA (nvcuda.dll).

Por que assim: o nvcuda.dll vem com o driver da NVIDIA, então não é preciso
instalar o CUDA Toolkit. Os "kernels" (programas que rodam na GPU) estão
escritos em PTX, uma linguagem intermediária que o próprio driver compila na
hora para a placa que estiver no computador.

Dois testes:
  1. alu_stress  - milhões de contas (FMA em ponto flutuante + hash inteiro).
                   O resultado tem que ser IDÊNTICO toda vez. Se um bit mudar,
                   o clock está alto demais (instável).
  2. mem_write / mem_verify - escreve um padrão em boa parte da memória de
                   vídeo, lê de volta e conta os erros. Também mede a banda
                   (GB/s): memória instável corrige erros sozinha e fica lenta.

Cuidado com o Windows: se um kernel demorar mais de ~2 s, o Windows acha que
a placa travou e reinicia o driver (TDR). Por isso cada lançamento é calibrado
para durar ~120 ms.
"""

from __future__ import annotations

import ctypes
import hashlib
import statistics
import time
from dataclasses import dataclass, field
from typing import Callable

PTX_SOURCE = r"""
.version 7.0
.target sm_52
.address_size 64

.visible .entry alu_stress(
    .param .u64 p_out,
    .param .u32 p_iters
)
{
    .reg .pred  %p<2>;
    .reg .b32   %r<12>;
    .reg .f32   %f<8>;
    .reg .b64   %rd<4>;

    ld.param.u64    %rd1, [p_out];
    ld.param.u32    %r1, [p_iters];
    mov.u32         %r2, %ctaid.x;
    mov.u32         %r3, %ntid.x;
    mov.u32         %r4, %tid.x;
    mad.lo.s32      %r5, %r2, %r3, %r4;
    mul.lo.u32      %r6, %r5, 0x9E3779B1;
    add.u32         %r6, %r6, 1;
    and.b32         %r7, %r5, 1023;
    cvt.rn.f32.u32  %f1, %r7;
    fma.rn.f32      %f1, %f1, 0f3A83126F, 0f3F800000;
    add.f32         %f2, %f1, 0f3F000000;
    add.f32         %f3, %f1, 0f40000000;
    add.f32         %f4, %f1, 0f40400000;
    mov.u32         %r8, 0;
$L_alu_loop:
    setp.ge.u32     %p1, %r8, %r1;
    @%p1 bra        $L_alu_done;
    fma.rn.f32      %f1, %f1, 0f3F7FBE77, 0f3C23D70A;
    fma.rn.f32      %f2, %f2, 0f3F7FBE77, 0f3C23D70A;
    fma.rn.f32      %f3, %f3, 0f3F7FBE77, 0f3C23D70A;
    fma.rn.f32      %f4, %f4, 0f3F7FBE77, 0f3C23D70A;
    fma.rn.f32      %f1, %f1, 0f3F7FBE77, 0f3C23D70A;
    fma.rn.f32      %f2, %f2, 0f3F7FBE77, 0f3C23D70A;
    fma.rn.f32      %f3, %f3, 0f3F7FBE77, 0f3C23D70A;
    fma.rn.f32      %f4, %f4, 0f3F7FBE77, 0f3C23D70A;
    mad.lo.u32      %r6, %r6, 1664525, 1013904223;
    shr.u32         %r9, %r6, 13;
    xor.b32         %r6, %r6, %r9;
    add.u32         %r8, %r8, 1;
    bra.uni         $L_alu_loop;
$L_alu_done:
    add.f32         %f5, %f1, %f2;
    add.f32         %f6, %f3, %f4;
    add.f32         %f7, %f5, %f6;
    mov.b32         %r10, %f7;
    xor.b32         %r11, %r6, %r10;
    mul.wide.u32    %rd2, %r5, 4;
    add.s64         %rd3, %rd1, %rd2;
    st.global.u32   [%rd3], %r11;
    ret;
}

.visible .entry mem_write(
    .param .u64 p_buf,
    .param .u32 p_n,
    .param .u32 p_seed
)
{
    .reg .pred  %p<2>;
    .reg .b32   %r<12>;
    .reg .b64   %rd<4>;

    ld.param.u64    %rd1, [p_buf];
    ld.param.u32    %r1, [p_n];
    ld.param.u32    %r2, [p_seed];
    mov.u32         %r3, %ctaid.x;
    mov.u32         %r4, %ntid.x;
    mov.u32         %r5, %tid.x;
    mad.lo.s32      %r6, %r3, %r4, %r5;
    mov.u32         %r7, %nctaid.x;
    mul.lo.u32      %r7, %r7, %r4;
$L_w_loop:
    setp.ge.u32     %p1, %r6, %r1;
    @%p1 bra        $L_w_done;
    xor.b32         %r8, %r6, %r2;
    mul.lo.u32      %r8, %r8, 0x9E3779B1;
    shr.u32         %r9, %r8, 15;
    xor.b32         %r8, %r8, %r9;
    mul.wide.u32    %rd2, %r6, 4;
    add.s64         %rd3, %rd1, %rd2;
    st.global.u32   [%rd3], %r8;
    add.u32         %r6, %r6, %r7;
    bra.uni         $L_w_loop;
$L_w_done:
    ret;
}

.visible .entry mem_verify(
    .param .u64 p_buf,
    .param .u32 p_n,
    .param .u32 p_seed,
    .param .u64 p_err
)
{
    .reg .pred  %p<3>;
    .reg .b32   %r<14>;
    .reg .b64   %rd<5>;

    ld.param.u64    %rd1, [p_buf];
    ld.param.u32    %r1, [p_n];
    ld.param.u32    %r2, [p_seed];
    ld.param.u64    %rd4, [p_err];
    mov.u32         %r3, %ctaid.x;
    mov.u32         %r4, %ntid.x;
    mov.u32         %r5, %tid.x;
    mad.lo.s32      %r6, %r3, %r4, %r5;
    mov.u32         %r7, %nctaid.x;
    mul.lo.u32      %r7, %r7, %r4;
$L_v_loop:
    setp.ge.u32     %p1, %r6, %r1;
    @%p1 bra        $L_v_done;
    xor.b32         %r8, %r6, %r2;
    mul.lo.u32      %r8, %r8, 0x9E3779B1;
    shr.u32         %r9, %r8, 15;
    xor.b32         %r8, %r8, %r9;
    mul.wide.u32    %rd2, %r6, 4;
    add.s64         %rd3, %rd1, %rd2;
    ld.global.u32   %r10, [%rd3];
    setp.ne.u32     %p2, %r10, %r8;
    @%p2 atom.global.add.u32 %r11, [%rd4], 1;
    add.u32         %r6, %r6, %r7;
    bra.uni         $L_v_loop;
$L_v_done:
    ret;
}
"""

# Códigos de erro do CUDA que aparecem quando a GPU fica instável
CUDA_SUCCESS = 0
CUDA_ERROR_INVALID_PTX = 218
CUDA_ERROR_LAUNCH_TIMEOUT = 702
CUDA_ERROR_LAUNCH_FAILED = 719

ALU_BLOCKS = 2048
ALU_THREADS = 256
MEM_BLOCKS = 1024
MEM_THREADS = 256


class CudaError(Exception):
    def __init__(self, func: str, code: int):
        self.func = func
        self.code = code
        super().__init__(f"{func} falhou com código CUDA {code}")


@dataclass
class StressOutcome:
    ok: bool
    reason: str = ""                 # "", "erro-calculo", "erro-memoria", "driver", "temperatura", "banda"
    alu_runs: int = 0
    mem_errors: int = 0
    bandwidth_gbps: float | None = None
    max_gpu_temp: int = 0
    max_power_w: float = 0.0
    max_core_mhz: int = 0
    alu_rate: float = 0.0            # rodadas de cálculo por segundo (desempenho)
    avg_power_w: float = 0.0         # consumo médio da GPU durante o teste
    details: list[str] = field(default_factory=list)


class GpuStress:
    """Carrega os kernels e roda o teste de estresse."""

    def __init__(self):
        self._cuda = ctypes.WinDLL("nvcuda.dll")  # type: ignore[attr-defined]
        self._ctx = ctypes.c_void_p()
        self._mod = ctypes.c_void_p()
        self._alu = ctypes.c_void_p()
        self._mw = ctypes.c_void_p()
        self._mv = ctypes.c_void_p()
        self._out = ctypes.c_uint64()
        self._buf = ctypes.c_uint64()
        self._err = ctypes.c_uint64()
        self.alu_iters = 2000
        self.reference: str | None = None
        self.mem_elems = 0
        self.stop_check: Callable[[], bool] | None = None  # cancelamento pela interface
        self._open()

    # ------------------------------------------------------------------
    def _call(self, name: str, *args) -> None:
        code = getattr(self._cuda, name)(*args)
        if code != CUDA_SUCCESS:
            raise CudaError(name, code)

    def _open(self) -> None:
        self._call("cuInit", ctypes.c_uint(0))
        dev = ctypes.c_int()
        self._call("cuDeviceGet", ctypes.byref(dev), ctypes.c_int(0))
        self._call("cuCtxCreate_v2", ctypes.byref(self._ctx), ctypes.c_uint(0), dev)
        self._call("cuModuleLoadData", ctypes.byref(self._mod), ctypes.c_char_p(PTX_SOURCE.encode()))
        self._call("cuModuleGetFunction", ctypes.byref(self._alu), self._mod, b"alu_stress")
        self._call("cuModuleGetFunction", ctypes.byref(self._mw), self._mod, b"mem_write")
        self._call("cuModuleGetFunction", ctypes.byref(self._mv), self._mod, b"mem_verify")

        out_bytes = ALU_BLOCKS * ALU_THREADS * 4
        self._call("cuMemAlloc_v2", ctypes.byref(self._out), ctypes.c_size_t(out_bytes))
        self._call("cuMemAlloc_v2", ctypes.byref(self._err), ctypes.c_size_t(4))

        free, total = ctypes.c_size_t(), ctypes.c_size_t()
        self._call("cuMemGetInfo_v2", ctypes.byref(free), ctypes.byref(total))
        # Usa 60% da memória livre, no máximo 2 GiB (cabe em índice de 32 bits).
        mem_bytes = min(int(free.value * 0.6), 2 * 1024**3) // 4 * 4
        self.mem_elems = mem_bytes // 4
        self._call("cuMemAlloc_v2", ctypes.byref(self._buf), ctypes.c_size_t(mem_bytes))

    def close(self) -> None:
        if self._ctx:
            try:
                self._cuda.cuCtxDestroy_v2(self._ctx)
            except Exception:
                pass
            self._ctx = ctypes.c_void_p()

    def reopen(self) -> None:
        """Depois de uma queda do driver o contexto fica inválido; recria."""
        self.close()
        time.sleep(5)  # o Windows leva alguns segundos para recuperar o driver
        self._open()

    # ------------------------------------------------------------------
    def _launch(self, func, blocks: int, threads: int, args: list) -> None:
        # cuLaunchKernel recebe um vetor de PONTEIROS para cada argumento.
        arr = (ctypes.c_void_p * len(args))(*[ctypes.addressof(a) for a in args])
        self._call("cuLaunchKernel", func,
                   ctypes.c_uint(blocks), ctypes.c_uint(1), ctypes.c_uint(1),
                   ctypes.c_uint(threads), ctypes.c_uint(1), ctypes.c_uint(1),
                   ctypes.c_uint(0), None, arr, None)
        self._call("cuCtxSynchronize")

    def _run_alu(self) -> str:
        iters = ctypes.c_uint(self.alu_iters)
        self._launch(self._alu, ALU_BLOCKS, ALU_THREADS, [self._out, iters])
        size = ALU_BLOCKS * ALU_THREADS * 4
        host = (ctypes.c_ubyte * size)()
        self._call("cuMemcpyDtoH_v2", host, self._out, ctypes.c_size_t(size))
        return hashlib.sha256(bytes(host)).hexdigest()

    def _run_mem(self, seed: int) -> tuple[int, float]:
        """Escreve e confere a memória. Devolve (erros, banda em GB/s)."""
        n = ctypes.c_uint(self.mem_elems)
        s = ctypes.c_uint(seed & 0xFFFFFFFF)
        self._call("cuMemsetD32_v2", self._err, ctypes.c_uint(0), ctypes.c_size_t(1))
        t0 = time.perf_counter()
        self._launch(self._mw, MEM_BLOCKS, MEM_THREADS, [self._buf, n, s])
        self._launch(self._mv, MEM_BLOCKS, MEM_THREADS, [self._buf, n, s, self._err])
        dt = time.perf_counter() - t0
        errs = ctypes.c_uint()
        self._call("cuMemcpyDtoH_v2", ctypes.byref(errs), self._err, ctypes.c_size_t(4))
        moved = self.mem_elems * 4 * 2  # escrita + leitura
        return errs.value, moved / dt / 1e9

    # ------------------------------------------------------------------
    @property
    def flops_per_run(self) -> float:
        """Operações de ponto flutuante de uma rodada: 8 FMA por iteração, 2 operações por FMA."""
        return ALU_BLOCKS * ALU_THREADS * self.alu_iters * 8 * 2

    def calibrate(self, target_ms: float = 120.0) -> None:
        """Ajusta o tamanho do kernel para não estourar o limite de 2 s do Windows."""
        self.alu_iters = 500
        for _ in range(6):
            t0 = time.perf_counter()
            self._run_alu()
            ms = (time.perf_counter() - t0) * 1000
            if ms <= 0:
                break
            scale = target_ms / ms
            new = int(self.alu_iters * scale)
            self.alu_iters = max(100, min(new, 2_000_000))
            if 0.8 < scale < 1.25:
                break

    def make_reference(self) -> None:
        """Roda o cálculo no clock de fábrica. Duas rodadas têm que bater."""
        a = self._run_alu()
        b = self._run_alu()
        if a != b:
            raise RuntimeError("A GPU deu resultados diferentes mesmo no clock de fábrica.")
        self.reference = a

    def run(self, seconds: float, sample: Callable[[], tuple[int, float, int]],
            temp_stop_c: int) -> StressOutcome:
        """Roda o estresse por `seconds` segundos.

        `sample()` devolve (temperatura, potência, clock do núcleo) lidos pela NVML.
        """
        if self.reference is None:
            raise RuntimeError("Chame make_reference() antes de run().")
        out = StressOutcome(ok=True)
        bands: list[float] = []
        powers: list[float] = []
        t_start = time.monotonic()
        end = t_start + seconds
        last_sample = 0.0
        seed = 1
        try:
            while time.monotonic() < end:
                if self.stop_check and self.stop_check():
                    break
                for _ in range(8):
                    if self._run_alu() != self.reference:
                        out.ok, out.reason = False, "erro-calculo"
                        out.details.append("Resultado de cálculo diferente da referência.")
                        return self._finish(out, bands, powers, t_start)
                    out.alu_runs += 1
                errors, gbps = self._run_mem(seed)
                seed += 1
                bands.append(gbps)
                if errors:
                    out.ok, out.reason, out.mem_errors = False, "erro-memoria", errors
                    out.details.append(f"{errors} erros de memória detectados.")
                    return self._finish(out, bands, powers, t_start)
                if time.monotonic() - last_sample >= 1.0:
                    last_sample = time.monotonic()
                    temp, power, core = sample()
                    if time.monotonic() - t_start > 3:  # ignora o início, enquanto o clock sobe
                        powers.append(power)
                    out.max_gpu_temp = max(out.max_gpu_temp, temp)
                    out.max_power_w = max(out.max_power_w, power)
                    out.max_core_mhz = max(out.max_core_mhz, core)
                    if temp >= temp_stop_c:
                        out.ok, out.reason = False, "temperatura"
                        out.details.append(f"GPU chegou a {temp} °C (limite {temp_stop_c} °C).")
                        return self._finish(out, bands, powers, t_start)
        except CudaError as exc:
            out.ok, out.reason = False, "driver"
            out.details.append(str(exc))
        return self._finish(out, bands, powers, t_start)

    @staticmethod
    def _finish(out: StressOutcome, bands: list[float], powers: list[float], t_start: float) -> StressOutcome:
        if bands:
            out.bandwidth_gbps = statistics.median(bands)
        if powers:
            out.avg_power_w = round(statistics.mean(powers), 1)
        elapsed = time.monotonic() - t_start
        if elapsed > 0:
            out.alu_rate = round(out.alu_runs / elapsed, 3)
        return out

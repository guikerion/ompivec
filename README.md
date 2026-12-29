<div align="center">

# ompivec 2.2.1

**Direct x86-64 Machine-Code Compiler (`PE64 EXE` · `PE64 DLL` · `ELF64`) & Native HTTP/WebSocket Server**

[![CI](https://github.com/guikerion/ompivec/actions/workflows/ci.yml/badge.svg)](https://github.com/guikerion/ompivec/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/guikerion/ompivec?style=flat-square&color=A371F7)](https://github.com/guikerion/ompivec/releases)
[![GitHub Stars](https://img.shields.io/github/stars/guikerion/ompivec?style=flat-square&color=58A6FF)](https://github.com/guikerion/ompivec/stargazers)
[![License](https://img.shields.io/badge/license-MIT--0-3FB950?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%20x64%20%7C%20Linux-blue?style=flat-square)](#platform-matrix)
[![Codegen](https://img.shields.io/badge/codegen-x86--64%20%7C%20AVX2%20%7C%20FMA3-orange?style=flat-square)](#why-ompivec-speed--highlights)
[![Dependencies](https://img.shields.io/badge/dependencies-zero-brightgreen?style=flat-square)](#quick-start)

*Zero LLVM · Zero GCC/NASM/Linker on Windows · Zero GC · Raw opcodes emitted straight to native binaries*

</div>

---

## Why ompivec? (Speed & Highlights)

| Metric / Capability | Measured Value / Detail |
| :--- | :--- |
| **Native PE64 DLL (`--target dll`)** | **`~25 KB`** (25,600 B, sorted `.edata`, Win64 ABI, 6 args, callable from C/C++/C#/Python) |
| **Native PE64 EXE (GUI / Console)** | **`9 KB`** console / **`28 KB`** GUI suite (`omv_suite`, 28,672 B, compact PE64 + on-demand IAT) |
| **Universal `.omc` Container (`OMCV`)** | **`~7.8 KB`** (`OMLZ` LZ77: 3,630 B -> 2,574 B shader, CRC32-verified, optional XOR encryption) |
| **Static Linux ELF64 (`--target linux`)** | **`32 KB`** (real x86-64, no `libc`: `i64`, `const fn`, `while/if/else`, `&&/||`, `sys_write`) |
| **Compile Speed** | **`~340 ms`** end-to-end (source -> optimized PE64 machine code) |
| **SIMD / Compute Kernel** | Hand-encoded **`4x16` 8-YMM `AVX2 + FMA3`** matmul (2x K-unroll, 1-16 threads) + `prefetchnta` / `vmovntps` streaming |
| **Peephole & Loop Optimizer** | Constant folding, identity elimination (`*0`, `+0`, `-0`, `&0`, `\|0`, `^0`), shifts/`LEA`, `inc`/`dec`, branchless `cmovg` |
| **Zero-GC Memory** | 64B-aligned bump arena (`arena_alloc`/`mark`/`rewind`) + live watchpoints (`rdtsc`) & time-travel snapshots |
| **Simple Syntax** | `+=`, `-=`, `*=`, `/=`, `%=`, `++`, `--`, `print`/`emit`, truthy `if flag {}`, auto-typed vars, inline `asm {}`, `const fn` |
| **Extra Tools** | **44.1 kHz FSK Audio Modem** (`--to-audio`/`--from-audio`), sandboxed VM (`--emulate`), auto-fixer (`--fix`), ISA inspector (`--inspect`) |

---

## Embedded Quantized INT8 Neural Net (Zero Python / Zero CUDA)

Run real forward passes loading quantized weights straight from disk in a **~12 KB `kernel32`-only EXE**:

* `rmsnorm_f32(x, w, out, n)` — Llama-style RMSNorm (double-precision accumulation)
* `gemm_i8_f32(A, B_i8, scale, C, M, N, K)` — dynamic **INT8 quantized GEMM** with per-channel dequantization directly in AVX2 `ymm` registers (`vpmovsxbd` + `vcvtdq2ps` + `vmulps` + `vfmadd231ps`)
* `silu_f32(x, out, n)` — SwiGLU / Llama activation using native hardware `x87 f2xm1+fscale` `exp()` (zero `libm`)
* `softmax_f32(x, out, n)` — numerically stable softmax (`x - max`)
* `gemm_f32(A, B, C, M, N, K)` — dynamic AVX2+FMA3 float32 GEMM (`i-k-j` cache order)

---

## How Is ompivec Different from Python?

| Aspect | Python (CPython) | ompivec |
| :--- | :--- | :--- |
| **Execution** | Bytecode interpreted on a VM | Direct **x86-64 machine code** (raw opcodes emitted in C#) |
| **Runtime / Size** | Requires Python interpreter + runtime | Standalone **`~25 KB` DLL / `9 KB` console / `28 KB` GUI EXE** (zero external runtime) |
| **Memory & GC** | Reference counting + GC + GIL | **Zero GC**, 64B-aligned arena, raw pointers (`mem_r*`/`mem_w*`), `#[repr(C)]` |
| **Low-Level Control** | Needs C/Cython/NumPy extensions | Built-in **inline `asm {}`**, `AVX2`/`FMA3`, `rdtsc`, `VirtualProtect`, AOB scanner |
| **Python Interop** | Host language | Builds native x64 DLLs callable directly from **Python `ctypes`** (plus `--target py` PyTorch export) |

> **Scope note:** ompivec is an independent low-level compiler & systems engineering project (PE64/DLL/ELF64 binary format emission, hand-encoded x86-64/AVX2/FMA3 opcodes, RFC 6455 WebSockets, and GLSL shaders). It is **not** a production replacement for GCC, Clang, or Rust — it intentionally stays small and dependency-free.

---

## How It Was Built

* **Compiler & Binary Emitters (`C# / .NET Framework 4.0`)**: Handwritten x86-64 codegen, expression parser, peephole & loop optimizer, `const fn` evaluator, `#[repr(C)]` layout engine, inline `asm {}` assembler, and raw **PE64 EXE**, **PE64 DLL (`.edata`)**, and **ELF64** builders (`bootstrap/ompivec.cs`, `ompivec_v2.cs`).
* **Native Windows OS Interop (`Win32 / Win64 ABI`)**: Direct IAT imports for `kernel32.dll`, `user32.dll`, `gdi32.dll`, `opengl32.dll`, `ws2_32.dll`, `winmm.dll`, and `wininet.dll`.
* **Linux Native Runtime & Server (`POSIX C11 + pthreads`)**: Standalone HTTP/1.1 + RFC 6455 WebSocket server with custom FIPS 180-4 SHA-1, Base64, `HEAD` support, sanitized WS rooms, and allowlisted HTTP/HTTPS `/api/proxy` (`linux/omv_server.c`), plus X11/GLX OpenGL shader (CRC32-verified, error-logged) & AVX2/FMA3 runner (`linux/omv_linux_runner.c`).
* **GPU & Packaging**: Live hot-reloading **GLSL 1.20** raytracer (`shaders/omvtrace.glsl`), Pong + Bench + 3D Arena demo, `OMCV`/`OMLZ` containers, and `.oma` macro addons.

---

## Code Previews

### 1. Clean Syntax, Struct Layout, Compile-Time Eval, Inline ASM, Watchpoints & Time-Travel
~~~omv
#[repr(C)]
struct Player {
    tag: u8;
    hp:  u32;
    id:  u64;
}

const fn sum_to(n) {
    i64 s = 0; i64 i = 1;
    while i <= n { s += i; i++; }
    return s;
}
const BONUS = sum_to(10); // evaluated at compile time (55)

arena_init();
i64 p = arena_alloc(sizeof(Player));
mem_w32(p + offsetof(Player, hp), 100);
mem_snapshot(0, p, sizeof(Player));     // Time-Travel snapshot
mem_watch(0, p, sizeof(Player), "hp");  // Live watchpoint

i64 next_hp = 0;
asm {
    mov rcx, p
    mov rax, [rcx + 4]
    add rax, BONUS
    mov next_hp, rax
}
mem_w32(p + 4, next_hp);
mem_watch_poll(0);  // detects change + prints rdtsc cycles
mem_restore(0);     // instant rollback to hp = 100

i64 ok = 1;
if ok { print "ready"; } // truthy if + print shorthand
~~~

### 2. Build a 25 KB Native Windows x64 DLL (Callable from C / C++ / C# / Python)
~~~omv
export fn calc6(a, b, c, d, e, f) {
    if a > b && c > 0 { return a + b + c + d + e + f; }
    else { return (a + b) * (e + f); }
}
~~~
~~~cmd
ompivec.exe plugin.omv plugin.dll --target dll
~~~

---

## Quick Start

### Windows (zero external downloads)
~~~cmd
build.cmd
"omv_suite (Windows).exe"
omv.cmd
omv.cmd demo
~~~

HTTP / WebSocket / JSON CLI:
~~~cmd
ompivec.exe --serve --port 8080 --dir .
ompivec.exe --http GET http://127.0.0.1:8080/health
ompivec.exe --ws-ping ws://127.0.0.1:8080/ws
ompivec.exe --json "{\"ok\":true,\"v\":2}" --get v
~~~

### Linux & Docker
~~~sh
./omv.sh serve
./omv.sh bench "omv_suite (Win+Linux).omc" --threads 4
~~~
`Dockerfile` + `render.yaml` build the native C11 server (with `curl` + CA certificates for HTTPS proxy) and bind `0.0.0.0:$PORT` with `/health`.

---

## Platform Matrix

| Capability | Windows x64 | Linux x64 |
| :--- | :---: | :---: |
| Full AOT x86-64 Codegen (`PE64 EXE`) | Yes | Via `--target cpp --cc` (`g++ -O3`) |
| Native `PE64 DLL` Export (`--target dll`) | Yes | Cross-compiled by `ompivec.exe` |
| `#[repr(C)]`, `const fn`, `--emit-offsets` | Yes | Yes (via `ompivec.exe` / Mono) |
| HTTP/1.1 + WebSocket + JSON + Proxy | Yes (`--serve`) | Yes (`linux/omv_server.c`, native C11) |
| OpenGL Shaders & Multi-Thread AVX2 Bench | Yes (`.exe` / `.omc`) | Yes (`linux/omv_linux_runner.c`) |
| Static `ELF64` (`--target linux`, no `libc`) | Cross-compiled | Real x86-64 (`i64`, `const fn`, `repr(C)`, `while/if/else`, `&&/||`, `sys_write`) |

---

## License
**MIT-0 License** (attribution optional / appreciated) — see [LICENSE](LICENSE). Built by **guikerion**.

## What's New in v3.0.0
- **Modular compiler architecture (`partial class`)**: added `ompivec_ai.cs`, `ompivec_sys.cs`, and `ompivec_elf.cs` with zero bloat for unused helpers.
- **Universal AI training & tensor kernels (SSE2 x86-64)**: `vec_add_f32`, `vec_sub_f32`, `vec_mul_f32`, `vec_scale_f32`, `gemm_nt_f32`, `gemm_tn_f32`, `relu_bwd_f32`, `sgd_step_f32`, `ai_xavier_init_f32`, `mse_loss_f32`, `argmax_f32` (no lock-in to any model architecture; includes a pure `.omv` XOR MLP training test).
- **Universal `.omt` tensors (`OMT1` + CRC32)**: `omt_save(path, ptr, bytes)` / `omt_load(path, ptr, max_bytes)`.
- **Systems, memory & in-RAM compression**: O(1) freelist pools (`pool_create`, `pool_alloc`, `pool_free`), memory-mapped files (`file_map`, `file_unmap`), native `OMLZ` round-trip (`omlz_compress_mem`, `omlz_decompress_mem`), `read_line`, `cmdline_ptr`, `str_ptr`.
- **Native JSON & HTTP/HTTPS POST**: `json_get_i64`, `json_get_str`, and `http_post_host(host, port, path, headers, body, tls)`.
- **Upgraded Linux ELF64 backend (`--target linux` + `--freestanding`)**: recursive stack-local `fn`, `mem_r*`/`mem_w*`, inline `asm {}`, `syscall(num, a1..a6)`, `addr()`, `table_ptr()`, strings, `break`/`continue`, and optional freestanding entry into `kmain`.
- **CLI & CI**: `--version` (`-v`), `tests/run_tests.cmd` with `assert()` checks integrated into GitHub Actions.
- **Bugfixes**:
  - Fixed AVX2 pattern scanner REX prefix (`0x4B` -> `0x49`) in `mem_scan_pattern` / `mem_scan_next`.
  - Fixed multi-case `switch` closing-brace balance (`sw.ExtraClose++`) and removed redundant `default` `if 1 == 1` warning.
  - Fixed `relu_bwd_f32` destination register (`0x0F` -> `0x07`, `xmm0` vs `xmm1`).
  - Fixed `omlz_decompress_mem` bounds REX prefix (`0x49` -> `0x48`) and switched JSON string/number scanners to `PatchRel32`.

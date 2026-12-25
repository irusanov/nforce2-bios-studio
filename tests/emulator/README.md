# Emulator tests

`crosscheck.py` compares the CPU core (`src/NF2BiosTool/Core/X86Cpu.cs`) with Unicorn on random instruction
sequences assembled with nasm. Needs `pip install unicorn`, `nasm` and `mono`/`mcs` (or any C# compiler).

    mcs -langversion:7.2 -out:Drv.exe Drv.cs ../../src/NF2BiosTool/Core/X86Cpu.cs
    python3 crosscheck.py <seed> <count>

Expect a small number of mismatches that are not bugs: instructions with undefined flags (`aaa`, `aam`, shifts by
more than 1, `bsf`/`bsr`, ...) followed by `lahf`/`pushf`, and random `popf` values that make Unicorn raise an exception.

`hooks.asm` is a tiny option ROM exercising INT hooks, far call/return, `les`, `rep stosw` and `enter`/`leave`.
Assemble with `nasm -f bin`, fix the checksum, and run it in the emulator window; the screen should say `OK`.

"""Run with python Tests/test_award_live.py (Keystone and Unicorn)."""
from pathlib import Path
import re
import struct
from keystone import Ks, KS_ARCH_X86, KS_MODE_16
from unicorn import Uc, UC_ARCH_X86, UC_MODE_16, UC_HOOK_INSN
from unicorn.x86_const import (UC_X86_REG_BP, UC_X86_REG_SP, UC_X86_REG_SS,
    UC_X86_REG_SI, UC_X86_REG_CS, UC_X86_INS_IN, UC_X86_INS_OUT)

here = Path(__file__).parent
asm = here.joinpath("AwardLive.asm").read_text()
code = bytes(Ks(KS_ARCH_X86, KS_MODE_16).asm(
    "\n".join(l for l in asm.splitlines() if not l.startswith(";")))[0])
source = (here.parent / "Core/LiveValues.cs").read_text(encoding="utf8")
body = source.split("byte[] Formatter(int puts)")[1].split("};")[0]
body = body.replace("(byte)(puts>>8)", "0x12").replace("(byte)puts", "0x34")
assert code == bytes(int(v,16) for v in re.findall("0x(..)",body))


def check(raw, fmt, mask, expected, inline):
    cpu = Uc(UC_ARCH_X86, UC_MODE_16)
    cpu.mem_map(0, 0x100000)
    cpu.mem_write(0xe0000, code)
    cpu.mem_write(0xe0200, bytes.fromhex("56 be 07 02 e9 f9 fd") +
                  struct.pack("<IHBBBH", 0x80000080, mask, 4, fmt, inline, 0x300))
    cpu.mem_write(0xe0300, b"\x02\0\0\x08Disabled\x01\0\x07Enabled")
    cpu.reg_write(UC_X86_REG_CS, 0xe000)
    cpu.reg_write(UC_X86_REG_SS, 0x2000)
    cpu.reg_write(UC_X86_REG_BP, 0x1000)
    cpu.reg_write(UC_X86_REG_SP, 0x8000)
    cpu.reg_write(UC_X86_REG_SI, 0x4321)
    cpu.mem_write(0x21101, bytes([32]))
    cpu.mem_write(0x28000, struct.pack("<HH", 0x400, 0xe000))
    writes = []
    cpu.hook_add(UC_HOOK_INSN, lambda u,p,s,d: raw << 4 if p==0xcfc else 123,
                 None, 1, 0, UC_X86_INS_IN)
    cpu.hook_add(UC_HOOK_INSN, lambda u,p,s,v,d: writes.append((p,v)),
                 None, 1, 0, UC_X86_INS_OUT)
    cpu.mem_write(0xf1234, b"\xcb")
    cpu.emu_start(0xe0200, 0xf1234, count=500)
    start = 0x20000 + cpu.reg_read(UC_X86_REG_SI)
    text = cpu.mem_read(start, 24).split(b"\0")[0].decode()
    assert text == ("("+expected+")" if inline else expected), text
    assert cpu.mem_read(0x21101,1)[0] == (30-len(text) if inline else 32)
    cpu.emu_start(0xf1234, 0xe0400, count=50)
    assert cpu.reg_read(UC_X86_REG_SP)==0x8004 and cpu.reg_read(UC_X86_REG_SI)==0x4321
    assert cpu.mem_read(0x21101,1)[0]==32
    assert writes==[(0xcf8,0x80000080),(0xcf8,123)]


for mode in (False,True):
    for case in [(0,136,3,"Disabled"),(1,136,3,"Enabled"),(2,136,3,"2"),
                 (3120,68,65535,"3120"),(255,98,255,"FF"),(1,1,1,"2T")]:
        check(*case,mode)
print("Award current value formatter passed")


def dispatch(image, stub, puts, segment, al, check_split=False):
    # Execute the real entry, guard, E000 dispatcher and reading. Substitute
    # only PCI input and the BIOS string printer. The guard checks CS.
    from unicorn import UC_HOOK_CODE
    from unicorn.x86_const import UC_X86_REG_AX, UC_X86_REG_IP
    cpu = Uc(UC_ARCH_X86, UC_MODE_16)
    cpu.mem_map(0, 0x100000)
    cpu.mem_write(0xe0000, image)
    base = segment << 4
    cpu.mem_write(base, image[65536:])
    cpu.mem_write(0xf0000 + puts, b"\xcb")
    cpu.reg_write(UC_X86_REG_CS, segment)
    cpu.reg_write(UC_X86_REG_SS, 0x2000)
    cpu.reg_write(UC_X86_REG_BP, 0x1000)
    cpu.reg_write(UC_X86_REG_SP, 0x8000)
    cpu.reg_write(UC_X86_REG_AX, al)
    cpu.mem_write(0x21101, bytes([32]))
    cpu.mem_write(0x28000, struct.pack("<H", 0x400))
    prints, writes = [], []
    cpu.hook_add(UC_HOOK_CODE, lambda u,a,s,d: prints.append(
        u.mem_read(0x20000 + u.reg_read(UC_X86_REG_SI), 10)),
        None, 0xf0000 + puts, 0xf0000 + puts)
    cpu.hook_add(UC_HOOK_INSN, lambda *args: 0, None, 1, 0, UC_X86_INS_IN)
    cpu.hook_add(UC_HOOK_INSN, lambda u,p,s,v,d: writes.append((p,v)),
                 None, 1, 0, UC_X86_INS_OUT)
    cpu.emu_start(base + stub, base + 0x400, count=500)
    assert cpu.reg_read(UC_X86_REG_IP) == 0x400
    assert cpu.reg_read(UC_X86_REG_SP) == 0x8002
    assert cpu.reg_read(UC_X86_REG_AX) == al
    if segment == 0xf000 and al == 0xaa:
        if check_split:
            assert len(prints) == 1 and prints[0].startswith(b"("), (hex(stub), prints)
            assert len(writes) == 2 and writes[0][0] == 0xcf8 and writes[1] == (0xcf8, 0)
            return
        assert prints == [b"(Disabled)"]
        assert writes == [(0xcf8, 0x80000080), (0xcf8, 0)]
    else:
        assert not prints and not writes


if __name__ == "__main__":
    import sys
    if len(sys.argv) == 5 and sys.argv[1] == "--split":
        import base64
        start, puts, count = map(int, sys.argv[2:])
        image = base64.b64decode(sys.stdin.read())
        for i in range(count):
            for segment, al in [(0xf000, 0xaa), (0xf000, 0x55), (0xb000, 0xaa)]:
                dispatch(image, start + 9 + i * 4, puts, segment, al, True)
        print(f"PASS {count} split handlers, draw, second call and CS guard")
    elif len(sys.argv) == 4:
        slot, puts, count = map(int, sys.argv[1:])
        image = sys.stdin.buffer.read()
        def word(offset):
            return struct.unpack_from("<H", image, 65536 + offset)[0]
        pairs = word(slot + 2)
        assert word(pairs) >= count
        for i in range(word(pairs)-count, word(pairs)):
            for segment, al in [(0xf000, 0xaa), (0xf000, 0), (0xb000, 0xaa)]:
                dispatch(image, word(pairs + 4*i + 4), puts, segment, al)
        print("Award dispatcher passed")


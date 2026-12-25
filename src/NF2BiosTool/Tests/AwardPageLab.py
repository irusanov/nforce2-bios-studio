"""Run Award's real-mode special-list scanner and Enter handler on an offline rebuild."""
import re
import hashlib
import struct
import subprocess
import sys
from pathlib import Path
from io import BytesIO

from unicorn import Uc, UC_ARCH_X86, UC_MODE_16, UC_HOOK_INTR, UC_HOOK_CODE
from unicorn.x86_const import (UC_X86_REG_AX as AX, UC_X86_REG_BX as BX,
    UC_X86_REG_BP as BP, UC_X86_REG_CX as CX, UC_X86_REG_SI as SI,
    UC_X86_REG_CS as CS, UC_X86_REG_DS as DS, UC_X86_REG_ES as ES,
    UC_X86_REG_SS as SS, UC_X86_REG_SP as SP, UC_X86_REG_IP as IP,
    UC_X86_REG_EFLAGS as FLAGS, UC_X86_REG_FS as FS, UC_X86_REG_DI as DI)


def check(condition, message):
    if not condition:
        raise ValueError(message)


def word(data, pos):
    return struct.unpack_from("<H", data, pos)[0]


def locate(data, pattern):
    hits = list(re.finditer(pattern, data, re.S))
    check(len(hits) == 1, "Missing or ambiguous firmware signature " + repr(pattern))
    return hits[0].start()


def save_cmos(system, ext, staged, flash):
    """Run the confirmed Save & Exit branch through the board's post-save callbacks."""
    from unicorn import UC_HOOK_INSN, UC_HOOK_CODE
    from unicorn.x86_const import UC_X86_INS_IN, UC_X86_INS_OUT
    e = system[:65536]
    anchor = locate(e, b"\x33\xff\xe8..\xbf..\xb5\x10\xb1\x7f\xe8")
    start = locate(e, b"\x60\x8a\x66\x32\x68..\xe8..\x88\x66\x32\x80\x7e\x19\x2f")
    check(0 < anchor-start < 256, "Unexpected Save_All_Cmos layout")
    table = 65536+word(e,anchor+6)
    u = Uc(UC_ARCH_X86,UC_MODE_16)
    u.mem_map(0,0x200000)
    u.mem_write(0x100000,b"A")  # A20 enabled
    check(len(flash)==524288,"Expected a 512 KiB flash map")
    u.mem_map(0xfff80000,524288)
    u.mem_write(0xfff80000,flash)
    u.mem_write(0xe0000,system)
    u.mem_write(0x10000,ext)
    bank = bytearray(staged)+bytearray(128)
    bank[0x32] = 20
    # Keep the test stack below 10000h. Some OEM callbacks copy flash to 30000h onward.
    u.mem_write(0x1000,bytes(bank))
    cmos = bytearray(256)
    index = [0,0]
    writes = set()
    def output(cpu, port, size, value, _):
        if not 0x70<=port<=0x73:
            return  # peripheral writes remain isolated in the simulation
        check(size==1, f"Unexpected CMOS OUT {port:x}")
        n = (port-0x70)//2
        if port%2:
            cmos[index[n]] = value
            writes.add(index[n])
        else:
            index[n] = value if n else value&127
    def read(cpu, port, size, _):
        if port == 0xe4:  # simulated controller ready, output buffer full
            return 1
        if port not in (0x71,0x73):
            return 0
        check(size==1, f"Unexpected CMOS IN {port:x}")
        return cmos[index[(port-0x70)//2]]
    u.hook_add(UC_HOOK_INSN,output,None,1,0,UC_X86_INS_OUT)
    u.hook_add(UC_HOOK_INSN,read,None,1,0,UC_X86_INS_IN)
    # The second branch handles No. Both it and Escape return without saving.
    work = locate(ext,b"\xe8..\x8b\x46\x30\x89\x46\x17\x80\x66\x14\x3d"
                      b".{18,30}\x75.\x9a..\x00\xe0\x68..\xe8..\x9a..\x00\xe0")
    decision = work-4
    separate = ext[decision:work:2] != b"\x75\x72"
    if separate:
        # Some builds share the save body between two menu actions.
        callers = [m.start() for m in re.finditer(b"\x75.\x72.\xe8..",ext,re.S)
                   if m.start()+7+struct.unpack_from("<h",ext,m.start()+5)[0] == work]
        check(len(callers)==1,"No unique confirmation call to Save & Exit")
        decision = callers[0]
    gate = work+locate(ext[work:work+65],b"\x75.\x9a..\x00\xe0\x68..\xe8..\x9a..\x00\xe0")
    guard = gate+struct.unpack_from("<h",ext,gate-2)[0]
    check(ext[guard:guard+2]==b"\x80\xbe" and ext[guard+4:guard+6]==b"\xaa\xc3",
          "Unknown POST Setup guard")
    u.mem_write(0x1000+word(ext,guard+2),b"\xaa")
    finish = gate+2+ext[gate+1]
    if separate:
        check(ext[finish]==0xc3,"Unexpected shared save return")
        finish = decision+7
    visits = []
    u.hook_add(UC_HOOK_CODE,lambda *args: visits.append(True),None,0xe0000+start,0xe0000+start)
    for r,v in [(CS,0x1000),(SS,0x100),(SP,0xeffe),(BP,0),(DS,0xf000)]:
        u.reg_write(r,v)
    for flags in (0x202,0x243):
        u.reg_write(FLAGS,flags)
        u.reg_write(SP,0xeffe)
        u.mem_write(0xfffe,b"\xfe\xff")
        u.emu_start(0x10000+decision,0x1fffe,count=100)
        check(u.reg_read(IP)==0xfffe and not writes and not visits,"Cancel reached CMOS")
    u.reg_write(FLAGS,0x242)
    u.reg_write(SP,0xeffe)
    u.emu_start(0x10000+decision,0x10000+finish,count=5000000)
    check(u.reg_read(SP)==0xeffe and u.reg_read(CS)==0x1000 and u.reg_read(IP)==finish and len(visits)==1,
          f"Save did not reach Setup cleanup ({u.reg_read(CS):04X}:{u.reg_read(IP):04X}, {len(visits)} saves)")
    check(set(range(16,128)) <= writes, "Incomplete lower CMOS save")
    if 128 in writes:
        check(set(range(128,184)) <= writes, "Incomplete second CMOS bank save")
    checks = 0
    while system[table]:
        lo,hi,dest = system[table:table+3]
        check(lo<=hi<128 and dest<127 and checks<16,"Unexpected checksum descriptor")
        check(sum(cmos[lo:hi+1])==int.from_bytes(cmos[dest:dest+2],"big"),"Wrong CMOS checksum")
        table += 3
        checks += 1
    check(checks>0,"No verified CMOS checksums")
    return bytes(cmos)


def test(tool, page, bios, host, preview=None):
    interactive = page.lower().endswith((".nf2tweaks",".nf7tweaks"))
    body = b""
    if interactive:
        # The helper builds the page with the app's pre-assembled renderer; only the colour table is needed here.
        location, value_role, colors = subprocess.check_output([tool, "--palette", bios],text=True).split()
        address = int(location)
        import xml.etree.ElementTree as ET
        layout = ET.parse(page).getroot().get("extensionLayout","Classic")
        tabbed = layout=="Tabbed" or (layout=="Automatic" and value_role=="0")
        palette = bytes.fromhex(colors)
    result = subprocess.run([tool, bios, page, host], input=body, capture_output=True)
    messages = result.stderr.decode(errors="replace").strip()
    check(result.returncode == 0, messages or "Page build failed")
    if messages:
        print(messages,file=sys.stderr)
    stream = BytesIO(result.stdout)
    launcher, callback, offset, host = struct.unpack("<IIII", stream.read(16))
    system, ext, language, pagemod = [stream.read(struct.unpack("<I", stream.read(4))[0]) for _ in range(4)]
    # The page data: NF2PAGE.BIN (loaded into 2000:0 in place of _EN_CODE.BIN while the page is open), or the tail of
    # _EN_CODE.BIN for older layouts.
    lang = pagemod or language
    check(len(system) == 131072 and len(ext) <= 65536 and len(lang) >= offset+4000,
          "Unexpected module layout")
    if interactive:
        locate(system, b"\xb9(?:\x80\x00|\x00\x01)\xbe\x00\x00\x8b\xc6\xbf..(?:\x3c\x80\x72\x03\xbf..)?\x0c\x80\x57\xe8..\x88\x02\x46\xe2")
        base = offset+4000
        check(bool(word(lang,base+4)&4)==tabbed,"Extension layout detection disagrees with renderer")
        descriptors = list(range(base+6,base+6+word(lang,base)*16,16))
        rows = [struct.unpack_from("<BBBBH",lang,p) for p in descriptors]
        fields = [r for r in rows if r[1]]
        children = {}
        for i,p in enumerate(descriptors):
            children.setdefault(word(lang,p+10),[]).append(i)
        # Settings that depend on a parent (descriptor +12 = parent descriptor, +14 kind, +15 value)
        depends = {i:(word(lang,p+12),lang[p+14],lang[p+15]) for i,p in enumerate(descriptors) if rows[i][1] and word(lang,p+12)}
        target = max((i for i,r in enumerate(rows) if r[1] and i not in depends),key=lambda i:rows[i][3],default=None)
        check(lang.endswith(body), "Wrong renderer")
        if address>=0:
            check(palette==system[65536+address:65536+address+8],"Palette changed during build")
    locate(ext, bytes.fromhex("bf a8 80 be 00 20"))
    scanner = locate(ext, b"\x8c\xc8\xe8..\x2e\xa1..\xe8..\x2e\xa1..\xe8..\xc7\x07\xff\xff\xc3")
    marker = locate(ext, re.escape(b"$SpeCR\xff\xff"))
    descriptor = locate(ext, re.escape(struct.pack("<HH", marker, 4)))
    table = word(ext, descriptor-2)
    enter = locate(ext, b"\x81\xbe..\x0d\x1c\x74\x02\xf8\xc3\xe8..\x74.")
    key = word(ext, enter+2)
    jump = enter+15+ext[enter+14]
    check(ext[jump:jump+2] == b"\x60\xba" and word(ext,jump+2) == table, "Enter table mismatch")
    status_check = ext[jump+4:jump+8] == bytes.fromhex("60 b9 01 00")
    dispatch = jump + (17 if status_check else 4)
    check(ext[dispatch] == 0xe8 and ext[dispatch+3:dispatch+7] == bytes.fromhex("9f 80 f9 01"),
          "Unsupported intermediate Enter handler")
    lookup = locate(ext, b"\x1e\xff\xb6..\x1f\x8b\xf2\x83\x3c\xff\xb1\x00\xf8")
    scratch = word(ext, lookup+3)

    u = Uc(UC_ARCH_X86, UC_MODE_16)
    u.mem_map(0, 0x100000)
    u.mem_write(0xe0000, system)
    u.mem_write(0x10000, ext)
    u.mem_write(0x20000, language)
    loads = []
    if pagemod:
        found = re.search(rb"\xbf(..)\xbe\x00\x20\x0e\x68..\x68(..)\xea(..)\x00\xf0", ext, re.S)
        check(found is not None, "Module loader not found")
        lang_di, loader, thunk = (int.from_bytes(found.group(k),"little") for k in (1,2,3))
        page_di = 0x8000 | ((0xB6+1)*4)
        # Award's E000 module loader: decompresses the module whose pool slot DI names into segment SI.
        def load_module(cpu, address, size, _):
            sp = cpu.reg_read(SP)
            target, ret, seg = struct.unpack("<HHH", cpu.mem_read(cpu.reg_read(SS)*16+sp, 6))
            check(target == loader and cpu.reg_read(SI) == 0x2000, "Unexpected module loader call")
            di = cpu.reg_read(DI)
            check(di in (lang_di, page_di), f"Unexpected module {di:04X}")
            data = pagemod if di == page_di else language
            cpu.mem_write(0x20000, data)
            loads.append(di)
            cpu.reg_write(SP, sp+6)
            cpu.reg_write(CS, seg)
            cpu.reg_write(IP, ret)
            cpu.reg_write(FLAGS, cpu.reg_read(FLAGS) & ~1)
        u.hook_add(UC_HOOK_CODE, load_module, None, 0xf0000+thunk, 0xf0000+thunk)
    # Emulate PCI configuration mechanism 1 in memory. Never forward port I/O.
    from unicorn import UC_HOOK_INSN
    from unicorn.x86_const import UC_X86_INS_IN, UC_X86_INS_OUT
    saved_selector=0x80000780
    selector=saved_selector
    reads=[]
    def pci_out(cpu,port,size,value,_):
        nonlocal selector
        check(port==0xcf8 and size==4,"Unexpected extension port write")
        selector=value
    def pci_in(cpu,port,size,_):
        check(port in (0xcf8,0xcfc) and size==4,"Unexpected extension port read")
        if port==0xcf8:
            return selector
        reads.append(selector)
        return register_sample
    u.hook_add(UC_HOOK_INSN,pci_out,None,1,0,UC_X86_INS_OUT)
    u.hook_add(UC_HOOK_INSN,pci_in,None,1,0,UC_X86_INS_IN)
    parent = bytes((n * 17 + 3) & 255 for n in range(4000))
    u.mem_write(0xb8000, parent)
    put = lambda p,v: u.mem_write(p, struct.pack("<H",v))
    get = u.reg_read
    setreg = u.reg_write

    def call(pc):
        setreg(CS, 0x1000)
        setreg(SS, 0x5000)
        setreg(SP, 0xeffe)
        put(0x5effe, 0xfffe)
        u.emu_start(0x10000+pc, 0x1fffe, count=30000000)
        check((get(CS),get(IP),get(SP)) == (0x1000,0xfffe,0xf000), "Bad return or stack")

    def scan():
        for r,v in [(DS,0x4000),(BX,table),(SI,marker),(CX,6),(BP,4)]:
            setreg(r,v)
        call(scanner)
        size = get(BX)-table
        check(0 < size <= 508 and size%4 == 0, "Invalid runtime list size")
        return list(struct.iter_unpack("<HH",u.mem_read(0x40000+table,size)))

    # REPE CMPSB can skip literal matches. Compare actual firmware scans.
    u.mem_write(0xf0000+launcher+25,b"\x00")
    baseline = scan()
    u.mem_write(0xf0000+launcher+25,b"$")
    pairs = scan()
    check([target for item,target in pairs if item == launcher] == [callback], "Launcher not registered")
    check(baseline == [pair for pair in pairs if pair[0] != launcher], "Other actions changed")

    keys = []
    calls = []
    pushed = []
    mode = 0x5003
    live = False
    nav = None

    class Nav:
        """Reference model of the Award-style extension page: state, keys and the expected screen."""
        def __init__(self, cmos, parent_screen):
            self.parent_screen = parent_screen
            self.n = len(descriptors)
            self.addr = descriptors
            self.index = {p:i for i,p in enumerate(descriptors)}
            self.flags = [lang[p+7] for p in descriptors]
            self.values = [((cmos[r[0]]&r[1])>>(r[2]&7)) if r[1] else 0 for r in rows]
            self.saved_top = {}
            if tabbed:
                self.sel = self.index[word(lang,descriptors[0]+12)]
            else:
                self.sel = 0
            self.top = self.sel
            self.popup = None
            self.done = False
            self.blocked = set()
            self.strings = base+6+16*self.n
            self.settle()

        def parent(self,i):
            p = word(lang,self.addr[i]+10)
            return None if p == 0 else self.index[p]

        def child(self,i):
            return self.index[word(lang,self.addr[i]+12)]

        def grey(self,i):
            """Greyed by its parent's value (or a greyed parent, up to 8 levels): shown, not editable."""
            for _ in range(8):
                if not self.mask(i) or i not in depends: return False
                parent,kind,value = depends[i]
                v = self.values[self.index[parent]]
                if (kind == 0 and v != value) or (kind == 1 and v == value) or (kind == 2 and v < value) or (kind == 3 and v > value):
                    return True
                i = self.index[parent]
            return False

        def showonly(self,i): return bool(self.mask(i) and rows[i][2]&8)
        def hidden(self,i): return bool((self.mask(i) or self.placeholder(i)) and rows[i][2]&0x10)
        def locked(self,i): return self.showonly(i) or self.grey(i)

        def choices(self,i):
            """Option values the box offers: all, or the visible list after the option texts (+2 bit 20h)."""
            if self.mask(i) and rows[i][2]&0x20:
                p = rows[i][4]+30*(self.maximum(i)+2)
                return list(lang[p+1:p+1+lang[p]])
            return list(range(self.maximum(i)+1))

        def first(self,i): return bool(self.flags[i]&1)
        def last(self,i): return bool(self.flags[i]&2)
        def gap(self,i): return bool(self.flags[i]&32)
        def placeholder(self,i): return bool(self.flags[i]&4)
        def numeric(self,i): return bool(self.flags[i]&8)
        def mask(self,i): return rows[i][1]
        def maximum(self,i): return rows[i][3]

        def label(self,i):
            p = word(lang,self.addr[i]+8)
            return lang[p:p+41]

        def ensure(self):
            if self.sel < self.top:
                self.top = self.sel
                return
            while True:
                count = 1+sum(1+int(self.gap(d)) for d in range(self.top+1,self.sel+1) if not self.hidden(d))
                if count <= 18:
                    return
                self.top += 1

        def option_width(self):
            i = self.sel
            longest = max(len(lang[rows[i][4]+30*k:rows[i][4]+30*k+30].rstrip(b" ")) for k in self.choices(i))
            return max(longest+10,len(self.label(i).rstrip(b" "))+4,30)

        def key(self,code):
            result = self.key1(code)
            self.settle()
            return result

        def key1(self,code):
            al,ah = code&255,code>>8
            i = self.sel
            if self.popup is not None:
                kind = self.popup[0]
                if kind == "list":
                    _,choice,first = self.popup
                    last = len(self.choices(i))-1
                    if ah == 1: self.popup = None
                    elif ah == 28:
                        self.values[i] = self.choices(i)[choice]
                        self.popup = None
                    else:
                        if ah == 72: choice = choice-1 if choice > 0 else last
                        elif ah == 80: choice = choice+1 if choice < last else 0
                        elif ah == 73: choice = max(0,choice-12)
                        elif ah == 81: choice = min(last,choice+12)
                        elif ah == 71: choice = 0
                        elif ah == 79: choice = last
                        self.popup = ("list",choice,first)
                        self.scroll()
                else:
                    _,typed,value = self.popup
                    if ah == 1: self.popup = None
                    elif ah == 28:
                        if typed == 0: self.popup = None
                        elif value > self.maximum(i): self.popup = ("number",0,0)
                        else:
                            self.values[i] = value
                            self.popup = None
                    elif ah == 14:
                        if typed: self.popup = ("number",typed-1,value//10)
                    elif 48 <= al <= 57 and typed < 3:
                        self.popup = ("number",typed+1,value*10+al-48)
                return None
            if al == 43 or (al != 45 and ah == 73):
                if self.mask(i) and self.locked(i): self.blocked.add(i)
                elif self.mask(i) and rows[i][2]&0x20:
                    c = self.choices(i)
                    pos = c.index(self.values[i]) if self.values[i] in c else -1
                    self.values[i] = c[(pos+1)%len(c)]
                elif self.mask(i):
                    self.values[i] = self.values[i]+1 if self.values[i] < self.maximum(i) else 0
            elif al == 45 or ah == 81:
                if self.mask(i) and self.locked(i): self.blocked.add(i)
                elif self.mask(i) and rows[i][2]&0x20:
                    c = self.choices(i)
                    pos = c.index(self.values[i]) if self.values[i] in c else len(c)
                    self.values[i] = c[pos-1 if pos > 0 else len(c)-1]
                elif self.mask(i):
                    v = self.values[i]
                    self.values[i] = 0 if v > self.maximum(i) else self.maximum(i) if v == 0 else v-1
            elif ah in (72,80):
                # Up/Down skip greyed settings, like a stock Award page
                start = i
                for _ in range(64):
                    i = self.step(i,ah == 80)
                    if self.selectable(i) or i == start: break
                self.sel = i
                self.ensure()
            elif ah == 28:
                if self.placeholder(i):
                    pass
                elif not self.mask(i):
                    self.saved_top[i] = self.top
                    self.sel = self.top = self.child(i)
                elif self.locked(i):
                    self.blocked.add(i)
                elif self.numeric(i):
                    self.popup = ("number",0,0)
                else:
                    c = self.choices(i)
                    self.popup = ("list",c.index(self.values[i]) if self.values[i] in c else 0,0)
                    self.scroll()
            elif ah == 1:
                p = self.parent(i)
                if p is None or (tabbed and self.parent(p) is None):
                    self.done = True
                else:
                    self.sel = p
                    self.top = self.saved_top[p]
                    self.ensure()
            elif ah == 63:
                self.values = [((cmos_now()[r[0]]&r[1])>>(r[2]&7)) if r[1] else 0 for r in rows]
            elif ah in (64,65,68):
                self.done = True
                return code
            elif tabbed and ah in (75,77):
                t = self.parent(i)
                if self.parent(t) is None:
                    if ah == 75:
                        if self.first(t):
                            while not self.last(t): t += 1
                        else:
                            t -= 1
                    else:
                        if self.last(t):
                            while not self.first(t): t -= 1
                        else:
                            t += 1
                    self.sel = self.top = self.child(t)
            return None

        def selectable(self,i): return not (self.placeholder(i) or self.hidden(i) or (self.mask(i) and self.locked(i)))

        def step(self,i,down):
            if down:
                if self.last(i):
                    while not self.first(i): i -= 1
                else:
                    i += 1
            else:
                if self.first(i):
                    while not self.last(i): i += 1
                else:
                    i -= 1
            return i

        def settle(self):
            """The cursor never rests on a greyed setting: move down to the next selectable row."""
            if self.popup is not None or self.done or self.selectable(self.sel): return
            start = i = self.sel
            for _ in range(64):
                i = self.step(i,True)
                if self.selectable(i) or i == start: break
            self.sel = i
            self.ensure()

        def scroll(self):
            _,choice,first = self.popup
            visible = min(12,len(self.choices(self.sel)))
            if choice < first: first = choice
            elif choice >= first+visible: first = choice-visible+1
            self.popup = ("list",choice,first)

        def commit(self,cmos):
            for i,(index,mask,shift,*_) in enumerate(rows):
                if mask:
                    cmos[index] = (cmos[index]&~mask&255)|((self.values[i]<<(shift&7))&255)

        # Expected screen
        def screen(self):
            s = bytearray(self.parent_screen)
            def put(r,c,text,attr):
                for k,ch in enumerate(text):
                    if 0 <= c+k < 80:
                        s[r*160+2*(c+k)] = ch
                        s[r*160+2*(c+k)+1] = attr
            NORMAL,HIGHLIGHT,SELECTED,MENU,HELP,SHOWONLY,ACTIVE = (palette[k] for k in (0,1,2,4,5,6,7))
            VALUE = palette[int(value_role)]
            put(1,0,b" "*80,MENU)
            for r in range(2,21):
                put(r,0,b" "*80,NORMAL)
            put(2,0,b"\xda"+b"\xc4"*78+b"\xbf",NORMAL)
            put(2,55,b"\xc2",NORMAL)
            for r in range(3,21):
                for c in (0,55,79):
                    put(r,c,b"\xb3",NORMAL)
            put(4,55,b"\xc3"+b"\xc4"*23+b"\xb4",NORMAL)
            text = lang[self.strings+80:self.strings+80+110]
            put(3,63,text[0:9],HELP)
            put(5,57,text[9:22],HELP)
            level = sum(1 for c in range(57,79) if self.parent_screen[5*160+2*c] == 16)
            p = self.parent(self.top)
            while p is not None:
                level += 1
                p = self.parent(p)
            level += 1-int(tabbed)
            put(5,70,b"\x10"*min(9,level),HELP)
            p = self.parent(self.top)
            if p is None or (tabbed and self.parent(p) is None):
                put(1,0,lang[self.strings:self.strings+80],MENU)
                if tabbed:
                    col,length = lang[self.addr[p]],lang[self.addr[p]+2]
                    for c in range(col,col+length):
                        s[160+2*c+1] = ACTIVE
            else:
                title = self.label(p).rstrip(b" ")
                put(1,(80-len(title))//2,title,MENU)
            expected_reads = []
            r, d, room, first = 3, self.top, 18, True
            more = True
            while True:
                if self.hidden(d):
                    if self.last(d):
                        more = False
                        break
                    d += 1
                    continue
                if not first and self.gap(d):
                    r += 1
                    room -= 1
                    if room == 0: break
                first = False
                self.row(put,d,r,expected_reads,NORMAL,SELECTED,SHOWONLY,VALUE)
                r += 1
                room -= 1
                if room == 0:
                    # full: the arrow only when a shown row follows
                    more = False
                    while not self.last(d):
                        d += 1
                        if not self.hidden(d):
                            more = True
                            break
                    break
                if self.last(d):
                    more = False
                    break
                d += 1
            if more: put(20,53,b"\x19",HIGHLIGHT)
            d = self.top
            while not self.first(d):
                d -= 1
                if not self.hidden(d):
                    put(3,53,b"\x18",HIGHLIGHT)
                    break
            i = self.sel
            if self.flags[i]&16:
                label = word(lang,self.addr[i]+8)
                ptr = label+41
                if self.flags[i]&128: ptr += 10 if lang[ptr+7]&128 else 8
                start = label-2-word(lang,label-2)
                r = 7
                while r <= 20:
                    count = lang[ptr]
                    if not count: break
                    line = bytes(c if 32 <= c < 127 else 63 for c in lang[start:start+count] if c != 10)
                    put(r,57,line,HELP)
                    start += count
                    ptr += 1
                    r += 1
            if self.popup is not None:
                if self.popup[0] == "list": self.option_box(put,s,NORMAL,SELECTED,HIGHLIGHT,MENU,HELP)
                else: self.number_box(put,s,NORMAL,SELECTED,MENU,HELP)
            return bytes(s), expected_reads

        def row(self,put,d,r,reads,NORMAL,SELECTED,SHOWONLY,VALUE):
            flags = self.flags[d]
            if not self.mask(d) and not self.placeholder(d):
                put(r,1,b"\x10",NORMAL)
            attr = (SELECTED if d == self.sel else SHOWONLY) if self.placeholder(d) else SHOWONLY if self.locked(d) else NORMAL
            text = (b"\xc4 " if flags&64 else b"")+self.label(d)
            put(r,3,text[:27],attr)
            if flags&128:
                live_ptr = word(lang,self.addr[d]+8)+41
                address,mask,shift,fmt = struct.unpack_from("<IHBB",lang,live_ptr)
                reads.append(address)
                raw = (register_sample>>shift)&mask
                digits = f"{raw+1}T" if fmt == 1 else f"{raw:X}" if fmt&32 else str(raw)
                if fmt&128:
                    mapping = word(lang,live_ptr+8)
                    for j in range(lang[mapping]):
                        key_bits,index,length = struct.unpack_from("<HBB",lang,mapping+1+j*4)
                        if key_bits == raw:
                            option = rows[d][4]+index*30
                            digits = lang[option:option+length].decode("ascii")
                            break
                inline = f" ({digits}) ".encode()
                put(r,31-len(inline),inline,NORMAL)
            if self.placeholder(d): return
            attr = SELECTED if d == self.sel else SHOWONLY if self.locked(d) else VALUE
            if not self.mask(d):
                put(r,31,lang[rows[d][4]:rows[d][4]+22].rstrip(b" "),attr)
                return
            if self.numeric(d):
                value = str(self.values[d]).encode()
            else:
                k = min(self.values[d],self.maximum(d)+1)
                value = lang[rows[d][4]+30*k:rows[d][4]+30*k+22].rstrip(b" ") or b" "
            put(r,31,b"["+value+b"]",attr)

        def box(self,put,s,r0,c0,w,h,NORMAL,MENU):
            for k in range(h):
                left,mid,right = (b"\xda",b"\xc4",b"\xbf") if k == 0 else (b"\xc0",b"\xc4",b"\xd9") if k == h-1 else (b"\xb3",b" ",b"\xb3")
                put(r0+k,c0,left+mid*(w-2)+right,NORMAL)
                if k:
                    for c in (c0+w,c0+w+1):
                        s[(r0+k)*160+2*c+1] = 8
            if r0+h < 25:
                for c in range(c0+2,c0+w+2):
                    s[(r0+h)*160+2*c+1] = 8
            title = self.label(self.sel).rstrip(b" ")
            put(r0,c0+1+(w-4-len(title))//2,b" "+title+b" ",MENU)

        def option_box(self,put,s,NORMAL,SELECTED,HIGHLIGHT,MENU,HELP):
            i = self.sel
            _,choice,first = self.popup
            inner = self.option_width()
            c = self.choices(i)
            visible = min(12,len(c))
            w = inner+2
            c0 = (80-w)//2
            r0 = (25-(visible+5))//2
            self.box(put,s,r0,c0,w,visible+5,NORMAL,MENU)
            for k in range(visible):
                j = first+k
                v = c[j]
                text = lang[rows[i][4]+30*v:rows[i][4]+30*v+30].rstrip(b" ")
                line = b" "+text+b"."*(inner-5-len(text))+b"["+(b"\xfe" if v == self.values[i] else b" ")+b"] "
                put(r0+1+k,c0+1,line,SELECTED if j == choice else NORMAL)
            if first > 0: put(r0+1,c0+inner+1,b"\x18",HIGHLIGHT)
            if first+visible <= len(c)-1: put(r0+visible,c0+inner+1,b"\x19",HIGHLIGHT)
            put(r0+visible+1,c0,b"\xc3"+b"\xc4"*inner+b"\xb4",NORMAL)
            text = lang[self.strings+80:self.strings+80+110]
            put(r0+visible+2,c0+1+(inner-20)//2,text[22:42],HELP)
            put(r0+visible+3,c0+1+(inner-9)//2,text[42:51],HELP)

        def number_box(self,put,s,NORMAL,SELECTED,MENU,HELP):
            i = self.sel
            _,typed,value = self.popup
            w = max(40,len(self.label(i).rstrip(b" "))+6)
            inner = w-2
            c0 = (80-w)//2
            r0 = 9
            self.box(put,s,r0,c0,w,6,NORMAL,MENU)
            text = lang[self.strings+80:self.strings+80+110]
            limit = text[73:87]+str(self.maximum(i)).encode()
            put(r0+1,c0+1+(inner-len(limit))//2,limit,NORMAL)
            put(r0+3,c0+3,text[51:73],NORMAL)
            digits = (str(value).zfill(typed).encode() if typed else b"").ljust(6)
            put(r0+3,c0+25,digits,SELECTED)
            put(r0+4,c0+1+(inner-23)//2,text[87:110],HELP)

    def cmos_now():
        return bytes(u.mem_read(0x50000,128))

    def interrupt(cpu, number, _):
        calls.append(number)
        if number == 0x10 and get(AX)>>8 == 15:
            setreg(AX,mode)
            setreg(BX,0)
        elif number == 0x16 and get(AX)>>8 == 5:
            pushed.append(get(CX))
        elif number == 0x16 and get(AX)>>8 == 0:
            if live:
                setreg(AX,preview.read_key(bytes(u.mem_read(0xb8000,4000))))
                return
            if interactive:
                expected_screen, expected_reads = nav.screen()
                video = bytes(u.mem_read(0xb8000,4000))
                if video != expected_screen:
                    for cell in range(2000):
                        if video[2*cell:2*cell+2] != expected_screen[2*cell:2*cell+2]:
                            break
                    r,c = divmod(cell,80)
                    got = bytes(video[r*160:(r+1)*160:2]).decode("latin-1")
                    want = bytes(expected_screen[r*160:(r+1)*160:2]).decode("latin-1")
                    raise ValueError(f"Screen differs at row {r} column {c} "
                                     f"(char {video[2*cell]:02X}/{expected_screen[2*cell]:02X}, "
                                     f"colour {video[2*cell+1]:02X}/{expected_screen[2*cell+1]:02X}):\n{got}\n{want}")
                check(reads == expected_reads,"Unexpected PCI reads")
                reads.clear()
                check(selector == saved_selector,"PCI address selector was not restored")
                check(keys, "Unexpected key read")
                code = keys.pop(0)
                nav.key(code)
                setreg(AX,code)
                return
            check(u.mem_read(0xb8000,4000) == lang[offset:offset+4000], "Page display mismatch")
            check(keys, "Unexpected key read")
            setreg(AX,keys.pop(0))
        else:
            raise ValueError("Unexpected interrupt " + hex(number))

    u.hook_add(UC_HOOK_INTR,interrupt)
    put(0x50000+scratch,0x4000)
    if status_check:
        # Model the active item in the Setup status cache.
        cache = locate(ext,b"\x1e\x52\xff\xb6..\x1f\xb2\x01\xbf..\x57\x83\x3d\x00")
        check(word(ext,cache+4) == scratch, "Unexpected status cache segment")
        put(0x40000+word(ext,cache+10),launcher)
    staged = bytearray([0xa5]*128)
    if interactive:
        for index,mask,*_ in fields:
            staged[index] &= ~mask
        u.mem_write(0x50000,bytes(staged))
    flash = Path(bios).read_bytes()
    blocked = False
    candidate = None
    replaces_isa = False
    def validate_boot(values):
        nonlocal blocked, candidate, replaces_isa
        persisted = save_cmos(system,ext,values,flash)
        for index,mask,*_ in fields:
            check((persisted[index]^values[index]) & mask == 0,
                  f"Save changed extension field {index:02X}h/{mask:02X}h")
        # Firmware can set unrelated bits (e.g. 41h bit 0). Compare with its
        # own save of the same buffer with the extension controls set to Auto.
        baseline = bytearray(values)
        for index,mask,*_ in fields:
            baseline[index] &= ~mask
        if baseline != values:
            reference = save_cmos(system,ext,baseline,flash)
            check(persisted[128:]==reference[128:],"Extension affected upper CMOS")
            for index in range(64,122):
                check(persisted[index]^reference[index] == values[index]^baseline[index],
                      f"Unexpected side effect at CMOS {index:02X}h")
        name = "NF2_OROM_v2.0_table.bin"
        template = Path(__file__).resolve().parent.parent/"Library"/"ROM"/name
        if not template.exists():
            template = Path(__file__).resolve().parents[3]/"Library"/"ROM"/name
        result = subprocess.run([tool,bios,page,str(host),"--boot",str(template)],
                                input=persisted+body,capture_output=True)
        if result.returncode and preview is not None:
            blocked = True
            return "CMOS save passed. Boot test blocked. "+result.stderr.decode(errors="replace").strip().splitlines()[-1]
        check(result.returncode == 0,result.stderr.decode(errors="replace").strip())
        check(len(result.stdout)>524385,"Incomplete boot validation result")
        image = result.stdout[:524288]
        replaces_isa = bool(result.stdout[524288])
        hashes = b"".join(hashlib.sha256(b).digest() for b in (system,ext,language))
        check(result.stdout[524289:524385]==hashes,"Setup modules changed during boot validation")
        check(candidate is None or candidate==image,"Firmware changed between test cases")
        check(save_cmos(system,ext,values,image)==persisted,"Final flash image changed CMOS save behavior")
        candidate = image
        return "CMOS save and checksums passed. "+result.stdout[524385:].decode().strip()

    UP,DOWN,ENTER,ESC,PLUS,MINUS = 0x4800,0x5000,0x1c0d,0x011b,0x4e2b,0x4a2d
    PGUP,PGDN,HOME,END,BACK,F5,F10 = 0x4900,0x5100,0x4700,0x4f00,0x0e08,0x3f00,0x4400
    LEFT,RIGHT = 0x4b00,0x4d00

    def script(attempt):
        """Keys for one session. Attempt 2 leaves every value at 0, 3 sets the widest list to 1,
        4 changes it, restores it with F5 and leaves with F10, 5 sets every setting to 1."""
        out = []
        # Track the values the keys set, so a setting its parent greys gets no edit keys (the page ignores
        # them there, and a list's keys would move the cursor instead).
        initial = cmos_now()
        vals = [((initial[r[0]]&r[1])>>(r[2]&7)) if r[1] else 0 for r in rows]
        def greyed(i):
            for _ in range(8):
                if i not in depends: return False
                parent,kind,value = depends[i]
                v = vals[descriptors.index(parent)]
                if (kind == 0 and v != value) or (kind == 1 and v == value) or (kind == 2 and v < value) or (kind == 3 and v > value):
                    return True
                i = descriptors.index(parent)
            return False
        def visit(parent):
            page = children[parent]
            for j,row in enumerate(page):
                flags = lang[descriptors[row]+7]
                if (rows[row][1] and (greyed(row) or rows[row][2]&0x18)) or flags&4 or \
                        (flags&4 and rows[row][2]&0x10):
                    # the cursor jumps over greyed, show-only and hidden settings and label lines
                    if rows[row][1]: skipped.add(row)
                    continue
                if flags&4:
                    out.append(ENTER)
                elif not rows[row][1]:
                    out.append(ENTER)
                    visit(descriptors[row])
                    out.append(ESC)
                else:
                    numeric = flags&8
                    top = rows[row][3]
                    if attempt == 2:
                        out.extend([PLUS,MINUS,MINUS,PLUS,PGUP,PGDN])
                        if numeric:
                            out.extend([ENTER]+[48+int(c) for c in str(top)]+[ord('9'),BACK,ESC])
                            if top < 999:
                                out.extend([ENTER]+[48+int(c) for c in str(top+1)]+[ENTER,ESC])
                        elif row == target:
                            out.extend([ENTER]+[DOWN]*min(13,top)+[PGUP,END,PGDN,HOME,UP,UP,ESC])
                    if attempt == 3 and row == target:
                        out.extend([ENTER,ord('1'),ENTER] if numeric else [ENTER,DOWN,ENTER])
                        vals[row] = 1
                    if attempt == 4 and row == target:
                        out.extend([MINUS,MINUS,F5])
                        vals[:] = [((initial[r[0]]&r[1])>>(r[2]&7)) if r[1] else 0 for r in rows]
                    if attempt == 5:
                        out.extend([ENTER,ord('1'),ENTER] if numeric else [ENTER,HOME,DOWN,ENTER])
                        vals[row] = 1
                if j+1 < len(page):
                    out.append(DOWN)
            if attempt == 5 and len(page) > 1:
                out.extend([DOWN,UP]+[UP]*(len(page)-1)+[UP,DOWN])
        if tabbed:
            tabs = children[0]
            for i,tab in enumerate(tabs):
                visit(descriptors[tab])
                if i+1 < len(tabs):
                    out.append(RIGHT)
            if len(tabs) > 1:
                out.extend([RIGHT,LEFT,LEFT,RIGHT])
        else:
            visit(0)
        out.append(F10 if attempt == 4 else ESC)
        return out

    skipped = set()
    for attempt,(k,mode,expected) in enumerate([(0x011b,0x5003,[]),(0x1c0d,0x5007,[16]),
                            (0x1c0d,0x5003,[16,22,22]),(0x1c0d,0x5003,[16,22,22]),
                            (0x1c0d,0x5003,[16,22,22]),(0x1c0d,0x5003,[16,22,22])]):
        calls.clear()
        pushed.clear()
        loads.clear()
        # Cover zero, a four-digit refresh interval, both boolean states,
        # and a value outside typical lookup tables.
        register_sample=(0,0,0x00020c30,0x00001264,0xa57b39ce,0x11111111)[attempt]
        keys[:] = [0x4800,0x011b]
        if interactive and attempt >= 2:
            skipped.clear()
            keys[:] = script(attempt)
            expected = [16]+[22]*(len(keys)+(attempt == 4))
            host_screen = bytes(u.mem_read(0xb8000,4000))
            nav = Nav(cmos_now(),host_screen)
        put(0x50000+key,k)
        for r,v in [(BP,0),(BX,launcher),(DS,0xf000),(ES,0x4000),(FLAGS,0x202)]:
            setreg(r,v)
        setreg(FS,0x3100)
        # Exercise a color edit after assembly, only in the emulator's RAM.
        if interactive and address>=0 and attempt==4:
            original_palette=palette
            palette=bytes.fromhex("78695a4b3c2d1e0f")
            u.mem_write(0xf0000+address,palette)
        call(enter)
        if interactive and address>=0 and attempt==4:
            palette=original_palette
            u.mem_write(0xf0000+address,palette)
        check(get(FS)==0x3100,"FS not restored")
        if interactive and attempt >= 2:
            check(nav.done and not keys,"Page did not close on the last key")
            check(pushed == ([F10] if attempt == 4 else []),"Wrong key handed to Award")
            nav.commit(staged)
            if attempt == 2:
                check(all(v == 0 for v,r in zip(nav.values,rows) if r[1]),"Attempt 2 changed a value")
                print("Auto",validate_boot(staged))
            if attempt == 3 and target is not None:
                check(nav.values[target] == 1,"Target not set")
            if attempt == 4 and target is not None:
                check(nav.values[target] == 1,"F5 did not restore the previous value")
            if attempt == 5:
                # a greyed setting keeps its value: its parent did not allow the edit
                unset = [nav.label(i).rstrip(b" ").decode("latin-1") for i,(v,r) in enumerate(zip(nav.values,rows)) if r[1] and v != 1 and i not in nav.blocked and i not in skipped]
                check(not unset,"Not every setting set: "+", ".join(unset))
            if attempt >= 2:
                check(not nav.blocked,"An edit key reached a greyed setting")
            check(u.mem_read(0x50000,128) == staged, "Unexpected staged CMOS change")
        check(calls == expected and bool(get(FLAGS)&1) == bool(expected), "Wrong key handling")
        check((get(BX),get(BP),get(DS),get(ES)) == (launcher,0,0xf000,0x4000), "Register leak")
        if pagemod:
            check(loads == ([page_di, lang_di] if attempt >= 2 else []), f"Page module not loaded, or _EN_CODE.BIN not reloaded ({loads})")
        check(u.mem_read(0xb8000,4000) == parent and u.mem_read(0x20000,len(language)) == language,
              "Display or language data not restored")
    if interactive:
        report = validate_boot(staged)
        print("Active",report)
    print(f"{'PARTIAL' if blocked else 'PASS'} {bios} host={host} launcher={launcher:04X} callback={callback:04X} actions={len(pairs)}")
    if preview is not None:
        live = True
        initial = bytes(128)
        u.mem_write(0x50000,initial)
        preview.start(host,("\n".join(filter(None,[messages,report]))),fields)
        while True:
            put(0x50000+key,0x1c0d)
            for r,v in [(BP,0),(BX,launcher),(DS,0xf000),(ES,0x4000),(FLAGS,0x202)]:
                setreg(r,v)
            call(enter)
            current = bytes(u.mem_read(0x50000,128))
            if getattr(preview,"closed",False):
                break
            result = validate_boot(current)
            print("User selection",result)
            if not preview.again(current,result):
                break
    if interactive and not blocked:
        return candidate, replaces_isa, "\n".join(filter(None,[messages,report])), host


if __name__ == "__main__":
    if sys.argv[1:2] == ["--build"]:
        _, _, helper, page, bios, host, target = sys.argv
        try:
            result = test(helper,page,bios,host)
            check(result is not None, "Boot validation did not complete. See the validation report.")
            image, replaces, report, _ = result
            Path(target+".txt").write_text(report,encoding="utf-8")
            Path(target).write_bytes(bytes([replaces])+image)
        except Exception as exc:
            sys.exit(str(exc) or "Extension validation failed")
        sys.exit(0)
    check(len(sys.argv) >= 5 and len(sys.argv)%2 == 1, "lab.exe page [bios host]...")
    for path, number in zip(sys.argv[3::2],sys.argv[4::2]):
        test(sys.argv[1],sys.argv[2],path,number)

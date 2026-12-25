import random, subprocess, sys, os, tempfile
from unicorn import *
from unicorn.x86_const import *

R=random.Random(int(sys.argv[1]) if len(sys.argv)>1 else 1)
N=int(sys.argv[2]) if len(sys.argv)>2 else 500
CF,PF,AF,ZF,SF,DF,OF=1,4,0x10,0x40,0x80,0x400,0x800
ARITH=CF|PF|AF|ZF|SF|OF

SZ={'b':8,'w':16,'d':32}
REG={'b':['al','cl','dl','ah','ch','dh'],'w':['ax','cx','dx'],'d':['eax','ecx','edx']}
def imm(s):
    v=R.choice([0,1,2,0x7f,0x80,0xff,0x7fff,0x8000,0xffff,0x7fffffff,0x80000000,0xffffffff,R.getrandbits(32)])
    return v & ((1<<SZ[s])-1)
MEMS=['[bx]','[bx+0x10]','[bx+si+4]','[di+0x20]','[bx+di]','[si]','[bp+0x10]','[bp+si]','[ebx+esi*2+0x10]','[edi*2+0x100]','[ebx]','[0x120]','[bx+si-0x8]']
def mem(): return R.choice(MEMS)
PTR={'b':'byte','w':'word','d':'dword'}
def rm(s):
    return R.choice(REG[s]) if R.random()<0.5 else PTR[s]+' '+mem()

def alu():
    op=R.choice(['add','or','adc','sbb','and','sub','xor','cmp','test'])
    s=R.choice('bwd'); m=0
    if op in('and','or','xor','test'): m=AF
    f=R.randrange(4)
    if f==0: t=f"{op} {R.choice(REG[s])}, {R.choice(REG[s])}"
    elif f==1: t=f"{op} {rm(s)}, {imm(s)}" if op!='test' or True else ''
    elif f==2: t=f"{op} {R.choice(REG[s])}, {PTR[s]} {mem()}" if op!='test' else f"test {R.choice(REG[s])}, {R.choice(REG[s])}"
    else: t=f"{op} {PTR[s]} {mem()}, {R.choice(REG[s])}"
    return t,m
def unary():
    op=R.choice(['inc','dec','neg','not']); s=R.choice('bwd')
    return f"{op} {rm(s)}",0
def shift():
    op=R.choice(['rol','ror','rcl','rcr','shl','shr','sar','sal'])
    s=R.choice('bwd'); n=R.randrange(1,SZ[s]) if R.random()<0.9 else R.randrange(1,32)
    if n>=SZ[s] and op not in('rcl','rcr'): n=R.randrange(1,SZ[s])
    cnt=str(n) if R.random()<0.6 else 'cl'
    pre=''
    if cnt=='cl': pre=f"mov cl, {n}\n"
    m=OF|(AF if op in('shl','shr','sar','sal') else 0)
    if n==1 and cnt!='cl': m=AF if op in('shl','shr','sar','sal') else 0
    if cnt=='cl' and n==1: m=AF if op in('shl','shr','sar','sal') else 0
    return pre+f"{op} {rm(s) if cnt!='cl' or True else ''}, {cnt}" ,m
def muldiv():
    k=R.choice(['mul','imul','div','idiv','imul2','imul3'])
    s=R.choice('bwd')
    if k in('mul','imul'):
        return f"{k} {rm(s)}",SF|ZF|AF|PF
    if k=='imul2':
        s=R.choice('wd'); return f"imul {R.choice(REG[s])}, {rm(s)}",SF|ZF|AF|PF
    if k=='imul3':
        s=R.choice('wd'); return f"imul {R.choice(REG[s])}, {rm(s)}, {R.choice([3,-5,0x1234,-0x3456,1000])}",SF|ZF|AF|PF
    allf=ARITH
    if k=='div':
        if s=='b': return f"mov ax, {R.randrange(1,256)}\nmov cl, {R.randrange(1,256)}\ndiv cl",allf
        if s=='w': return f"mov ax, {R.getrandbits(16)}\nxor dx,dx\nmov cx, {R.randrange(1,65536)}\ndiv cx",allf
        return f"mov eax, {R.getrandbits(32)}\nxor edx,edx\nmov ecx, {R.randrange(1,2**32)}\ndiv ecx",allf
    d=R.choice([2,3,7,-3,-7,100,-100,0x77])
    if s=='b': return f"mov al, {R.getrandbits(8)}\ncbw\nmov cl, {d & 0xff}\nidiv cl",allf
    if s=='w': return f"mov ax, {R.getrandbits(16)}\ncwd\nmov cx, {d & 0xffff}\nidiv cx",allf
    return f"mov eax, {R.getrandbits(32)}\ncdq\nmov ecx, {d & 0xffffffff}\nidiv ecx",allf
def movs():
    k=R.choice(['mov','xchg','lea','movzx','movsx','cbw','cwde','cwd','cdq','bswap','xadd','cmpxchg','setcc','cmov','lahf','sahf','flag','xlat','mem'])
    s=R.choice('bwd')
    if k=='mov':
        f=R.randrange(3)
        if f==0: return f"mov {R.choice(REG[s])}, {imm(s)}",0
        if f==1: return f"mov {rm(s)}, {R.choice(REG[s])}",0
        return f"mov {R.choice(REG[s])}, {PTR[s]} {mem()}",0
    if k=='xchg': return f"xchg {R.choice(REG[s])}, {rm(s)}",0
    if k=='lea':
        s=R.choice('wd'); return f"lea {R.choice(REG[s])}, {mem()}",0
    if k=='movzx':
        d=R.choice('wd'); sr=R.choice('b') if d=='w' else R.choice('bw'); return f"movzx {R.choice(REG[d])}, {rm(sr)}",0
    if k=='movsx':
        d=R.choice('wd'); sr=R.choice('b') if d=='w' else R.choice('bw'); return f"movsx {R.choice(REG[d])}, {rm(sr)}",0
    if k in('cbw','cwde','cwd','cdq'): return k,0
    if k=='bswap': return f"bswap {R.choice(REG['d'])}",0
    if k=='xadd': return f"xadd {rm(s)}, {R.choice(REG[s])}",0
    if k=='cmpxchg': return f"cmpxchg {rm(s)}, {R.choice(REG[s])}",0
    if k=='setcc': return f"{R.choice(['seto','setc','setz','setbe','sets','setp','setl','setle','setnz','seta'])} {rm('b')}",0
    if k=='cmov':
        s=R.choice('wd'); return f"{R.choice(['cmovo','cmovc','cmovz','cmovbe','cmovs','cmovp','cmovl','cmovle','cmovnz','cmova'])} {R.choice(REG[s])}, {rm(s)}",0
    if k=='lahf': return 'lahf',0
    if k=='sahf': return 'sahf',0
    if k=='flag': return R.choice(['clc','stc','cmc','cld','std']),0
    if k=='xlat': return 'xlatb',0
    return f"mov {R.choice(REG[s])}, [es:{R.choice(['bx','di','si'])}]" if False else f"mov {R.choice(REG[s])}, [ss:bx+si]",0
def bits():
    k=R.choice(['bt','bts','btr','btc','bsf','bsr','shld','shrd','btimm'])
    s=R.choice('wd')
    if k in('bt','bts','btr','btc'):
        if R.random()<0.5: return f"{k} {R.choice(REG[s])}, {R.choice(REG[s])}",ARITH & ~CF
        return f"mov cx, {R.randrange(0,40)}\n{k} {PTR[s]} {mem()}, {R.choice(REG[s])}" if False else f"{k} {R.choice(REG[s])}, {R.choice(REG[s])}",ARITH&~CF
    if k=='btimm': return f"{R.choice(['bt','bts','btr','btc'])} {rm(s)}, {R.randrange(0,32)}",ARITH&~CF
    if k in('bsf','bsr'): return f"{k} {R.choice(REG[s])}, {rm(s)}",ARITH&~ZF
    n=R.randrange(1,SZ[s]) 
    return f"{k} {rm(s)}, {R.choice(REG[s])}, {n}",ARITH&~(0) if n!=1 else (AF)
def stack():
    k=R.choice(['push','pop','pusha','popa','pushf','popf','pushimm','leave','pushd','pushpop'])
    s=R.choice('wd')
    if k=='push': return f"push {R.choice(REG[s])}",0
    if k=='pop': return f"push {R.choice(REG[s])}\npop {R.choice(REG[s])}",0
    if k=='pusha': return 'pushad' if s=='d' else 'pusha',0
    if k=='popa': return ('pushad\npopad' if s=='d' else 'pusha\npopa'),0
    if k=='pushf': return 'pushfd' if s=='d' else 'pushf',0
    if k=='popf': return (f"push {R.choice(REG[s])}\n"+('popfd' if s=='d' else 'popf')),ARITH|DF
    if k=='pushimm': return f"push {PTR[s]} {R.choice([1,-1,0x1234,0x7f])}",0
    if k=='pushd': return f"push {PTR[s]} {mem()}\npop {PTR[s]} {mem()}",0
    if k=='leave': return 'push bp\nmov bp, sp\nsub sp, 8\nleave',0
    return 'push ax\npop bx',0
def string():
    k=R.choice(['movs','cmps','stos','lods','scas'])
    s=R.choice('bwd'); suf={'b':'b','w':'w','d':'d'}[s]
    rep=R.choice(['','rep ','repe ','repne '])
    if k in('movs','stos','lods') and rep in('repe ','repne '): rep='rep '
    d=R.choice(['cld','std'])
    pre=f"{d}\nmov si, 0x40\nmov di, 0x200\nmov cx, {R.randrange(0,7)}\n"
    if d=='std': pre=f"std\nmov si, 0x80\nmov di, 0x280\nmov cx, {R.randrange(0,7)}\n"
    return pre+f"{rep}{k}{suf}\ncld",ARITH & ~(0) if k in('cmps','scas') else 0
def flow():
    k=R.choice(['jcc','loop','jcxz','call','daa','das','aaa','aas','aam','aad'])
    if k=='jcc':
        cc=R.choice(['jo','jno','jb','jae','je','jne','jbe','ja','js','jns','jp','jnp','jl','jge','jle','jg'])
        return f"cmp ax, bx\n{cc} .s\nmov dx, 0x1111\n.s: mov cx, 0x2222",0
    if k=='loop':
        return f"mov cx, {R.randrange(1,5)}\n.l: inc dx\n{R.choice(['loop','loope','loopne'])} .l",0
    if k=='jcxz': return f"mov cx, {R.choice([0,1])}\njcxz .z\nmov dx, 5\n.z: nop",0
    if k=='call': return "call .f\njmp .e\n.f: mov dx, 0x77\nret\n.e: nop",0
    if k=='daa': return 'daa',OF
    if k=='das': return 'das',OF
    if k=='aaa': return 'aaa',OF|SF|ZF|PF
    if k=='aas': return 'aas',OF|SF|ZF|PF
    if k=='aam': return f"aam {R.choice([10,16,3])}",OF|AF|CF
    return f"aad {R.choice([10,16,3])}",OF|AF|CF
GENS=[alu,alu,alu,unary,shift,shift,muldiv,movs,movs,bits,stack,string,flow]

def make_test():
    n=R.randrange(1,4)
    txt=[];mask=0
    for _ in range(n):
        t,m=R.choice(GENS)(); txt.append(t); mask|=m
    return "bits 16\n"+"\n".join(txt)+"\n",mask

def asm(src):
    with tempfile.TemporaryDirectory() as d:
        open(d+'/a.asm','w').write(src)
        r=subprocess.run(['nasm','-f','bin',d+'/a.asm','-o',d+'/a.bin'],capture_output=True,text=True)
        if r.returncode: return None,r.stderr
        return open(d+'/a.bin','rb').read(),None

def run_uc(code,regs,flags,ds,ss):
    uc=Uc(UC_ARCH_X86,UC_MODE_16)
    uc.mem_map(0,0x100000)
    uc.mem_write(0x10000,ds); uc.mem_write(0x20000,ss); uc.mem_write(0x30000,code+b'\xf4')
    names=[UC_X86_REG_EAX,UC_X86_REG_ECX,UC_X86_REG_EDX,UC_X86_REG_EBX,UC_X86_REG_ESP,UC_X86_REG_EBP,UC_X86_REG_ESI,UC_X86_REG_EDI]
    for n,v in zip(names,regs): uc.reg_write(n,v)
    uc.reg_write(UC_X86_REG_DS,0x1000);uc.reg_write(UC_X86_REG_ES,0x1000);uc.reg_write(UC_X86_REG_SS,0x2000);uc.reg_write(UC_X86_REG_CS,0x3000)
    uc.reg_write(UC_X86_REG_FS,0x1000);uc.reg_write(UC_X86_REG_GS,0x1000)
    uc.reg_write(UC_X86_REG_EFLAGS,flags|2)
    err=''
    try: uc.emu_start(0,0xFFFFF,count=2000)
    except UcError as e: err=str(e)
    out=[uc.reg_read(n) for n in names]
    fl=uc.reg_read(UC_X86_REG_EFLAGS)&0xFFFF
    return out,fl,bytes(uc.mem_read(0x10000,len(ds))),bytes(uc.mem_read(0x20000,len(ss))),err

tests=[]
for i in range(N):
    src,mask=make_test()
    code,e=asm(src)
    if code is None: print('ASM FAIL',e,src); continue
    regs=[R.getrandbits(32),R.getrandbits(32),R.getrandbits(32),0x100,0x80,0xC0,0x20,0x40]
    flags=R.getrandbits(16)&(ARITH|DF) & ~DF if 'std' not in src else 0
    flags=(R.getrandbits(16)&ARITH)
    ds=bytes(R.getrandbits(8) for _ in range(1024)); ss=bytes(R.getrandbits(8) for _ in range(256))
    tests.append((src,mask,code,regs,flags,ds,ss))

lines=[]
for src,mask,code,regs,flags,ds,ss in tests:
    lines.append(code.hex()+' '+' '.join('%08x'%r for r in regs)+' %04x '%flags+ds.hex()+' '+ss.hex())
p=subprocess.run(['mono','Drv.exe'],input='\n'.join(lines)+'\n',capture_output=True,text=True)
outs=p.stdout.strip().split('\n')
bad=0
for t,o in zip(tests,outs):
    src,mask,code,regs,flags,ds,ss=t
    f=o.split(' ')
    mine=[int(x,16) for x in f[:8]]; mf=int(f[8],16); mds=bytes.fromhex(f[9]); mss=bytes.fromhex(f[10]); merr=f[11] if len(f)>11 else ''
    ur,uf,uds,uss,uerr=run_uc(code,regs,flags,ds,ss)
    keep=~mask & (ARITH|DF)
    probs=[]
    if merr and not uerr: probs.append('mine faulted '+merr)
    if uerr and not merr: probs.append('unicorn error '+uerr)
    if not merr and not uerr:
        if mine!=ur: probs.append('regs mine=%s uc=%s'%([hex(x) for x in mine],[hex(x) for x in ur]))
        if (mf&keep)!=(uf&keep): probs.append('flags mine=%04x uc=%04x mask=%04x diff=%04x'%(mf,uf,mask,(mf^uf)&keep))
        if mds!=uds: 
            d=[i for i in range(len(mds)) if mds[i]!=uds[i]][:4]; probs.append('ds mem differs at %s'%d)
        if mss!=uss:
            d=[i for i in range(len(mss)) if mss[i]!=uss[i]][:4]; probs.append('ss mem differs at %s'%d)
    if probs:
        bad+=1
        if bad<=12: print('----\n'+src+'init regs '+' '.join('%08x'%r for r in regs)+' flags %04x'%flags+'\n'+'\n'.join(probs))
print('tests',len(tests),'mismatches',bad)

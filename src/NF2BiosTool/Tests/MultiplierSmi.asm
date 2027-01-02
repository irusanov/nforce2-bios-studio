; MultiplierSmi.asm - nForce2 FID change from SMM, appended to the SMM module (awardeyt.rom) of Award nForce2 BIOSes.
; Core/MultiplierSmi.g.cs holds the assembled bytes with their fixups; regenerate it with Tests/GenerateMultiplier.py.
; Core/MultiplierSmi.cs lays the pieces out at the end of the module (offset L):
;   L      ret                       (the last entry of a stock word table points here)
;   L+1    copy of the board's SW-SMI table (db command, dw handler; A1h -> acpion), then B0h -> fidchg, 60h-7Fh -> fidcmd, FFh
;   next multiple of 8: this code. ORIGIN = that offset, PM = the board's power management base + 400h
;          (4400h: ports 442Eh/442Fh; Gigabyte 1400h: 142Eh/142Fh).
; Follows the nf2-fidchg sequence (github.com/StaAVK/nf2-fidchg, how-it-works.md):
;   E4h bit 28 on, save 87h, 4x out dword 84h = NB FID, arm dword 0007_0002 at
;   SpecCycBase (PA[32] from UpperAddr[0]) through an uncached PSE-36 page,
;   clear UpperAddr[0], WRMSR FIDVID_CTL, restore UpperAddr, lag check on 87h.
; Trigger: out PM+2Fh,FID (bit 7 = force even if equal); out PM+2Eh,B0h.
;          or out PM+2Eh,60h+FID (no force).  Queries: PM+2Fh = 40h/41h/42h + B0h ->
;          current/max/start FID in PM+2Fh.
; Forced attempt: PM+2Fh = 20h+FID (bit 7 as above) + B0h runs even if the CPU reports no FID control. #GP from its
;          MSRs is caught. On a CPU with FID control it is a plain switch.
; Limits: MobilDebug (MSR C001_1014, undocumented, password in EDI) bit 3 = no maximum FID, bit 4 = C001_0041/0042
;          work on CPUs without FID control (both from the author of nf2-fidchg; confirmed, a locked Sempron switched from 9x to 10x). A switch above
;          the CPU's maximum sets bit 3 first, a forced attempt bits 3 and 4. If the CPU has no such register: as without it.
;          PM+2Fh = 43h + B0h reads bits 1-4, C0h + bits (1Eh) + B0h sets them; both answer 60h + the bits, or FBh.
;          The CPU clears them at reset. Bits 3 and 4 are set when the OS turns ACPI on (command A1h, at every start of
;          Windows): the A1h entry of the table copy points to acpion, which goes on to the board's own handler.
;          Windows XP installed as "Standard PC" (no ACPI) never sends it, so the first command after a boot sets them too.
; CPUID: desktop CPUs clear the FID control bit in CPUID 8000_0007h EDX, so other programs (CPU-Z) don't read the current
;          multiplier. ucload loads a microcode update that makes it return EDX = 7, as on a mobile CPU. It runs right after bits
;          3 and 4 are set (A1h or the first command), only on the five cores the update exists for, and only if C001_0042 is
;          readable and no other update is active. It lasts until a reset. The microcode is from nf2-fidchg by StaAVK
;          (GPL-2.0-only, ucode/), the same for all cores except for the CPUID and the ROM address it replaces.
; Setup item (assembled with SETUP defined, only appends code): command B1h, sent by POST twice (MultiplierPost.cs). See postcmd.
; Status in PM+2Fh after the SMI: new CFID (00-1F), FEh = I/O lag after switch,
;          FDh = special-cycle address not usable, FFh = FID out of range,
;          FCh = the CPU has no FID control (CPUID 8000_0007h EDX bit 1 clear), nothing touched,
;          FBh = the CPU refused (its MSRs faulted).
;
; Runs in SMM real mode (big real), CS = SS = A800h or B800h, offsets = module offsets.
; With PMODE defined (EPoX 8RPP5215 and its relatives, Core/MultiplierProtected.cs): that BIOS runs its SMI code in 16-bit protected mode, with the
;          module at SMBASE = top of memory - 1 MB and the stack in another segment (A0000h). Real mode code can't run up there, so the handler stays in
;          protected mode: it writes through DS (the module's data selector), catches #GP with an own IDT and has a fixed page of the module for the page directory.

        bits 16
        cpu 686

%ifndef ORIGIN
%define ORIGIN 6458h                ; AN7 17-19
%endif
%ifndef PM
%define PM 4400h
%endif

%ifdef PMODE
%define W ds                      ; a code segment can't be written in protected mode
CODE_SEL equ 08h                  ; selectors of the module's GDT: base SMBASE, 64 KB
DATA_SEL equ 10h
FLAT_SEL equ 20h                  ; 4 GB from 0
CODE_DESC equ 10h                 ; descriptor of CODE_SEL, as module offset
PAGE_DIR equ 6000h                ; unused parts of the module: a page, and 960 bytes that don't cross one
UC_BLOCK equ 0E800h
%else
%define W cs
%endif

        org ORIGIN

%ifndef PMODE
gdt:                              ; the CPU never reads descriptor 0, its place holds the GDTR
gdtr:   dw gdt_end - gdt - 1
gdtr_b: dd 0
%else
v_base  dd 0                      ; linear address of the module
v_pdb   dw 0                      ; PDE of the module itself, module offset
%endif
v_fid   db 0
v_nbfid db 0
%ifndef PMODE
        ; 08h: 16-bit code, base A8000h (patched at run time from CS), limit FFFFh
gdt_code:
        dw 0FFFFh, 0
        db 0, 9Ah, 00h, 0
        ; 10h: flat 4 GB data
        dw 0FFFFh, 0
        db 0, 92h, 0CFh, 0
gdt_end:
%endif

v_cr0   dd 0
v_cr3   dd 0
v_cr4   dd 0
v_ua_lo dd 0
v_ua_hi dd 0
v_arm   dd 0                      ; linear = low 32 bits of the special-cycle address
v_pdi   dw 0                      ; byte offset of its PDE in the directory
v_pde0  dd 0                      ; saved module dwords overwritten by the directory
v_pden  dd 0
v_87    db 0

; Own real-mode vector table with only #GP (13) in it, loaded while the handler runs
v_trap  db 0                      ; 1 = forced attempt on a CPU without FID control, 2 = the switch itself faulted
v_sp    dw 0
v_res   dw 0                      ; where to go on after a fault
v_ret   dw 0                      ; return address of mobset
v_idt   times 6 db 0              ; the interrupted system's IDTR
%ifndef PMODE
idtr:   dw 13 * 4 + 3
idtr_b: dd 0
gp_vec: dw gp_fault, 0            ; vector 13 (segment set at run time)
%else
idtr:   dw 13 * 8 + 7
idtr_b: dd 0
gp_vec: dw gp_fault, CODE_SEL, 8600h, 0         ; vector 13: 16-bit interrupt gate
%endif
v_first db 1                      ; 1 until the first command after a boot (POST loads the module again)
v_ds    dw 0                      ; ucload
v_es    dw 0
v_acpi:                           ; the board's own handler of command A1h (MultiplierSmi.cs fills it in)
        dw 0

fidmult db 22,23,24,25,10,11,12,13,14,15,16,17,18,19,20,21      ; multiplier x 2 per FID
        db 6,38,8,40,26,27,28,42,30,44,32,33,34,36,46,48

; Microcode update (960 bytes): header, 8 match addresses, 32 lines of 28 bytes. All that is not listed here is FFh
UC_SIZE equ 960
uc_head:
        dd 12232026h              ; date
        dw 0, 8007h               ; patch ID, low word = CPUID signature
        dw 2                      ; loader ID
        db 32, 0
        dd 12DAD119h              ; checksum of the 32 lines
        dd 0, 0
        dd 0                      ; CPUID signature
        dd 0AAAAAA00h
uc_code:                          ; lines 6 and 7, reached through match address 3
        dd 0FFFFFCFFh, 0FEFFFF3Fh, 0FFFFF3FFh, 0E3FFFCFFh, 0FFFFCFFFh, 0CFFFF3FFh, 0DFFF0003h
        dd 0FFF07FFFh, 07FFF9FFDh, 0FFFBFFFFh, 0FFFFFFFDh, 0FFEFFFFFh, 0FFFFFFF7h, 0000000C0h
uc_end:

; ---------------------------------------------------------------------------
fidcmd:                           ; command 60h+FID: pass FID through PM + 2Fh
        mov dx, PM + 2Eh
        in al, dx
        sub al, 60h
        mov dx, PM + 2Fh
        out dx, al
        ; fall through
fidchg:
        pushad
        push ds
        push es
%ifdef PMODE
        push DATA_SEL
        pop ds
%endif
        cli
        mov byte [W:v_trap], 0
        call trapon
        mov [W:v_sp], sp
        shr byte [W:v_first], 1  ; the first command lifts the limits too, in case ACPI was never turned on by A1h
        jnc .again
        mov bl, 18h
        call mobset
        call ucload
.again:
        mov word [W:v_res], .refused

        mov dx, PM + 2Fh          ; the MobilDebug bits don't need FID control
        in al, dx
        cmp al, 43h
        je .bits
        mov ah, al
        and ah, 0E1h
        cmp ah, 0C0h
        je .bits

        ; Everything else, queries too: a CPU without FID control (multiplier-locked desktop parts) has none of the
        ; MSRs below
        mov eax, 80000000h
        cpuid
        cmp eax, 80000007h
        jb .nofid
        mov eax, 80000007h
        cpuid
        test dl, 02h              ; FID control
        jnz .fid
.nofid: mov dx, PM + 2Fh
        in al, dx
        and al, 60h
        cmp al, 20h               ; 20h+FID = forced attempt
        mov al, 0FCh
        jne .status
        inc byte [W:v_trap]
        mov bl, 18h
        call mobset
.fid:
        mov dx, PM + 2Fh
        in al, dx
        mov bl, al                ; bl = request
        cmp al, 40h               ; 40h/41h/42h: report current/max/start FID
        jb .notq
        cmp al, 42h
        ja .notq
        mov ecx, 0C0010042h
        rdmsr
        cmp bl, 41h
        jne .q1
        shr eax, 16
.q1:    cmp bl, 42h
        jne .q2
        shr eax, 8
.q2:    and al, 1Fh
        jmp .status
.bits:                            ; 43h = read, C0h + bits = write MobilDebug bits 1-4
        mov bl, al
        mov ecx, 0C0011014h
        mov edi, 9C5A203Ah
        rdmsr
        cmp bl, 43h
        je .show
        and al, 0E1h
        and bl, 1Eh
        or al, bl
        wrmsr
        rdmsr
.show:  and al, 1Eh
        or al, 60h
        jmp .status
.notq:
        mov al, 0FFh
        mov bh, bl
        and bl, 7Fh
        cmp bl, 3Fh
        ja .status
        and bl, 1Fh               ; 20h+FID is a plain switch on a CPU with FID control
        mov [W:v_fid], bl

        mov ecx, 0C0010042h       ; FIDVID_STATUS
        rdmsr
        and al, 1Fh
        test bh, 80h
        jnz .go
        cmp al, bl
        je .status                ; already there: report CFID

.go:
        cmp byte [cs:v_trap], 0
        je .probed
        ; Forced: read FIDVID_CTL, so a refusal shows before the northbridge is armed. No trial write: with a non-zero
        ; SGTC the CPU goes into the stop grant delay even if FIDC is 0 (AMD 25264, table 3), and hangs
        dec cx                    ; C001_0041h
        rdmsr
.probed:
        mov ecx, 0C0010042h       ; above the CPU's maximum: lift it
        rdmsr
        shr eax, 16
        and eax, 1Fh
        movzx ecx, byte [cs:v_fid]
        mov cl, [cs:ecx+fidmult]
        cmp cl, [cs:eax+fidmult]
        jbe .inmax
        mov bl, 08h
        call mobset
.inmax:
        ; special-cycle address: SpecCycBase (C001_0103) + PA[32] = UpperAddr[0]
        mov ecx, 0C0010104h
        rdmsr
        mov [W:v_ua_lo], eax
        mov [W:v_ua_hi], edx
        mov ecx, 0C0010103h
        rdmsr
        mov [W:v_arm], eax
        mov word [W:v_res], .late
        mov esi, eax
        shr esi, 22               ; PDE index
        mov al, 0FDh
        jz .status                ; index 0 clashes with the identity PDE
        shl si, 2
        mov [W:v_pdi], si
%ifdef PMODE
        mov edx, [cs:v_base]
        shr edx, 22
        shl dx, 2
        add dx, PAGE_DIR
        add si, PAGE_DIR
        mov [W:v_pdb], dx
        mov [W:v_pdi], si
        cmp si, dx                ; one entry can't map both
        je .status
%endif

        ; NB 0:0.0 E4h bit 28 = FID_Change enable (CF8 is saved by the SMM entry stub)
        mov dx, 0CF8h
        mov eax, 800000E4h
        out dx, eax
        mov dx, 0CFCh
        in eax, dx
        test eax, 10000000h
        jnz .e4ok
        or eax, 10000000h
        out dx, eax
.e4ok:
        ; FID for the northbridge: codes 10h+ have no ROMSIP row, use 03h (12.5x)
        mov al, [cs:v_fid]
        cmp al, 10h
        jb .nbf
        mov al, 03h
.nbf:   mov [W:v_nbfid], al

        in al, 87h
        mov [W:v_87], al

%ifndef PMODE
        ; ---- page directory = this module's own first 4 KB (A8000h) --------
        xor eax, eax
        mov ax, cs
        shl eax, 4                ; A8000h
        mov [W:v_cr3], eax       ; temporarily: directory base
        lea edx, [eax + gdt]      ; GDT linear base = CS*16 + gdt (module offset)
        mov [W:gdtr_b], edx
        mov [W:gdt_code+2], ax   ; code base 15:0
        shr eax, 16
        mov [W:gdt_code+4], al   ; code base 23:16

        mov eax, [cs:0]
        mov [W:v_pde0], eax
        mov si, [cs:v_pdi]
        mov eax, [cs:si]
        mov [W:v_pden], eax
        mov dword [W:0], 00000083h            ; 4 MB at 0: P RW PS
        mov eax, [cs:v_arm]
        and eax, 0FFC00000h
        mov edx, [cs:v_ua_lo]
        and edx, 1
        shl edx, 13                            ; PSE-36: PA[32] in PDE bit 13
        or eax, edx
        or eax, 9Bh                            ; P RW PWT PCD PS
        mov [W:si], eax

        lgdt [cs:gdtr]
%else
        ; ---- page directory = an unused page of this module, which has to map the module itself too ----
        mov ebx, [cs:v_base]
        lea eax, [ebx + PAGE_DIR]
        mov [W:v_cr3], eax        ; temporarily: directory base
        and ebx, 0FFC00000h
        or ebx, 83h                            ; P RW PS
        mov di, [cs:v_pdb]
        mov eax, [cs:di]
        mov [W:v_pde0], eax
        mov [W:di], ebx
        mov si, [cs:v_pdi]
        mov eax, [cs:si]
        mov [W:v_pden], eax
        mov eax, [cs:v_arm]
        and eax, 0FFC00000h
        mov edx, [cs:v_ua_lo]
        and edx, 1
        shl edx, 13                            ; PSE-36: PA[32] in PDE bit 13
        or eax, edx
        or eax, 9Bh                            ; P RW PWT PCD PS
        mov [W:si], eax
        push FLAT_SEL                          ; no segment register is loaded while paging is on
        pop es
%endif
        mov eax, cr4
        mov [W:v_cr4], eax
        or eax, 10h                            ; PSE
        mov cr4, eax
        mov eax, cr3
        xchg eax, [W:v_cr3]                   ; v_cr3 = old CR3
        mov cr3, eax
        mov eax, cr0
        mov [W:v_cr0], eax

        ; ---- steps 2-6 of nf2-fidchg, back to back -------------------------
        movzx eax, byte [cs:v_nbfid]
        mov dx, 84h
        out dx, eax
        out dx, eax
        out dx, eax
        out dx, eax

        mov edi, [cs:v_arm]
        mov eax, [cs:v_cr0]
        or eax, 80000001h                      ; PE + PG
        mov cr0, eax
%ifndef PMODE
        jmp 08h:.pm
.pm:
        mov ax, 10h
        mov es, ax
%else
        jmp short .pm
.pm:
%endif
        mov dword [es:edi], 00070002h          ; FID_Change for the northbridge
        mov eax, [cs:v_cr0]
        mov cr0, eax                           ; back to real mode, paging off
%ifndef PMODE
        push word [cs:gp_vec+2]                ; = the real mode CS
        push word .rm
        retf
%else
        jmp short .rm
%endif
.rm:
        mov ecx, 0C0010104h                    ; UpperAddr[0] = 0: drop the CPU's own cycle
        mov eax, [cs:v_ua_lo]
        and eax, 0FFFFFFFEh
        mov edx, [cs:v_ua_hi]
        wrmsr
        mov ecx, 0C0010041h                    ; FIDVID_CTL: FID, FIDC, SGTC
        movzx eax, byte [cs:v_fid]
        or eax, 00010000h
        mov edx, 00004E20h
        wrmsr
.restore:
        mov ecx, 0C0010104h
        mov eax, [cs:v_ua_lo]
        mov edx, [cs:v_ua_hi]
        wrmsr

        ; ---- undo paging setup ---------------------------------------------
        mov eax, [cs:v_cr3]
        mov cr3, eax
        mov eax, [cs:v_cr4]
        mov cr4, eax
        mov si, [cs:v_pdi]
        mov eax, [cs:v_pden]
        mov [W:si], eax
        mov eax, [cs:v_pde0]
%ifndef PMODE
        mov [W:0], eax
%else
        mov si, [cs:v_pdb]
        mov [W:si], eax
%endif
        xor ax, ax
        mov es, ax

        ; ---- lag check on 87h (as nf2-fidchg), then restore it ------------
        xor bp, bp                             ; 0 = no lag
        mov cx, 16
.lag:   mov al, cl
        shl al, 4
        or al, cl                              ; 11h, 22h ... FFh, 10h
        out 87h, al
        mov ah, al
        in al, 87h
        cmp al, ah
        je .lagok
        inc bp
.lagok: loop .lag
        mov al, [cs:v_87]
        out 87h, al

        mov ecx, 0C0010042h
        rdmsr
        and al, 1Fh
        cmp byte [cs:v_trap], 2
        jne .notref
        mov al, 0FBh
.notref:
        test bp, bp
        jz .status
        mov al, 0FEh
.status:
        o32 lidt [cs:v_idt]
        mov dx, PM + 2Fh
        out dx, al
        pop es
        pop ds
        popad
        ret

.refused:                         ; faulted before anything was changed
        mov al, 0FBh
        jmp .status
.late:                            ; faulted in the switch: put everything back
        mov byte [W:v_trap], 2
        jmp .restore

acpion:                           ; ACPI on: lift the limits, then the board's own handler with everything as it was
        pushad
%ifdef PMODE
        push ds
        push DATA_SEL
        pop ds
%endif
        call trapon
        mov [W:v_sp], sp
        mov bl, 18h
        call mobset
        call ucload
        o32 lidt [cs:v_idt]
%ifdef PMODE
        pop ds
%endif
        popad
        jmp [cs:v_acpi]

trapon:                           ; save the IDTR and load the own vector table; uses EAX
        o32 sidt [W:v_idt]
%ifndef PMODE
        mov ax, cs
        mov [W:gp_vec+2], ax
        movzx eax, ax
        shl eax, 4
        add eax, gp_vec - 13 * 4
%else
        mov eax, [cs:CODE_DESC+2] ; bits 0-23 of the base
        shl eax, 8
        mov al, [cs:CODE_DESC+7]
        ror eax, 8
        mov [W:v_base], eax
        add eax, gp_vec - 13 * 8
%endif
        mov [W:idtr_b], eax
        o32 lidt [cs:idtr]
        ret

mobset:                           ; set the BL bits of MobilDebug; a CPU that refuses is left as it is
        pop word [W:v_ret]       ; SP = v_sp, so a fault comes back to .done the same way
        mov word [W:v_res], .done
        mov ecx, 0C0011014h
        mov edi, 9C5A203Ah
        rdmsr
        or al, bl
        wrmsr
.done:  mov word [W:v_res], fidchg.refused
        jmp [cs:v_ret]

ucload:                           ; make CPUID report FID control, see above; needs bit 4 set. Uses all registers but SP
        pop word [W:v_ret]       ; as in mobset
        mov [W:v_ds], ds
        mov [W:v_es], es
        mov word [W:v_res], .done
        mov eax, 1
        cpuid
        mov bp, ax                ; signature
        mov bl, 56h               ; address of the microcode line to replace
        cmp ax, 06A0h
        je .core
        mov bl, 42h
        cmp ax, 0662h
        je .core
        cmp ax, 0670h
        je .core
        and al, 0FEh              ; 0680h, 0681h
        cmp ax, 0680h
        jne .done
.core:  push bx
        mov eax, 80000007h
        cpuid
        pop bx
        test dl, 02h              ; a mobile CPU
        jnz .done
        mov ecx, 8Bh              ; another update is active
        rdmsr
        test eax, eax
        jnz .done
        mov ecx, 0C0010042h       ; programs will read it, so it has to work
        rdmsr

        ; The block goes to the unused part of the stack area, MultiplierSmi.cs makes sure that there is room.
        ; No stack top puts it across a 4 KB page
%ifndef PMODE
        mov ax, cs
        mov es, ax
        mov ds, ax
        mov di, sp
        sub di, UC_SIZE + 100h
        and di, 0FFF0h
%else
        push ds
        pop es
        mov di, UC_BLOCK
%endif
        mov dx, di
        cld
        or eax, -1
        mov cx, UC_SIZE / 4
        rep stosd
        mov di, dx
        mov si, uc_head
        mov cx, uc_code - uc_head
        rep movsb
        add di, 32 + 6 * 28
        mov cx, uc_end - uc_code
        rep movsb
        mov di, dx
        mov [di+4], bp
        mov [di+24], bp
        mov bh, 0
        mov [di+32+12], bx
        mov [di+32+14], cx        ; 0

%ifndef PMODE
        mov ax, cs
        movzx eax, ax
        shl eax, 4
        movzx edx, dx
        add eax, edx              ; linear address, with DS and ES at 0 it is the offset too
        xor edx, edx
        mov ds, dx
        mov es, dx
%else
        mov eax, [cs:v_base]
        add eax, UC_BLOCK
        xor edx, edx
        push FLAT_SEL
        pop ds
        push FLAT_SEL
        pop es
%endif
        mov ecx, 0C0010020h
        wrmsr
.done:  mov ds, [cs:v_ds]
        mov es, [cs:v_es]
        mov word [W:v_res], fidchg.refused
        jmp [cs:v_ret]

gp_fault:                         ; no IRET (it would unmask NMI inside SMM), the frame is dropped
        mov sp, [cs:v_sp]
        jmp [cs:v_res]

%ifdef SETUP
; ---------------------------------------------------------------------------
; The variant that takes the multiplier from a Setup item, the BIOS's own one or "CPU Multiplier". POST sends B1h after it measured the CPU clock, and again shortly before Setup can open.
; First time:  switch to the multiplier chosen in Setup. The CPU is not touched at all if the option has none (Auto, Default), if
;              the CPU started with that multiplier anyway, or if the CMOS checksum is wrong.
;              A mark is set in CMOS before the switch. If it is found set, the last start didn't get to the second command: it is
;              cleared and this start keeps the startup multiplier.
; Second time: clear the mark.
; With AMI defined too (AMI BIOSes): POST loads the defaults itself when the checksum is wrong, and the checksum leaves out some bytes, so
; the code doesn't count it but adds the change of the mark to the stored sum. The CPU clock is at a fixed place, two words at F000:v_mhz.
setup_tail:
p_first db 0                      ; checksum range of the mark's CMOS bank, the sum is at p_check (high byte) and p_check + 1
p_check db 0
p_index db 0                      ; the item
p_mask  db 0
p_flag  db 0                      ; the mark's bit in CMOS byte p_findex
p_shift db 0
p_tasks:                          ; the POST tasks that stood in the task table (MultiplierSmi.cs puts them back)
        dw 0, 0
p_findex db 0
p_same  db 0                      ; FID bits to compare with the startup FID: 1Fh, or 0Fh if the board can't set the fifth one
p_fids  times 48 db 0FFh          ; option -> FID, FFh = keep the startup multiplier
p_end:
v_pfirst db 1                     ; POST loads the module again at every start
v_tried db 0

%ifndef PMODE
SAVED_BP equ 7FE4h                ; the interrupted code's EBP and SS in the CPU's SMM state save area (module at SMBASE + 8000h)
SAVED_SS equ 7FB0h
%else
SAVED_BP equ 0FFE4h               ; the module is at SMBASE
SAVED_SS equ 0FFB0h
%endif

postcmd:
        pushad
%ifdef PMODE
        push ds
        push DATA_SEL
        pop ds
%endif
        shr byte [W:v_pfirst], 1
        jnc .second
%ifndef AMI
        call cmsum
        jne .out
%endif
        mov al, [cs:p_findex]
        out 72h, al
        in al, 73h
        test al, [cs:p_flag]
        jnz .clear
        mov al, [cs:p_index]
        out 72h, al
        in al, 73h
        and al, [cs:p_mask]
        mov cl, [cs:p_shift]
        shr al, cl
.limit:                           ; for a list that starts at option 20h, MultiplierSmi.cs makes this cmp al,20h / jb .out and moves p_fids below back by 20h
        cmp al, p_end - p_fids
        jae .out
        movzx si, al
        mov bl, [cs:si+p_fids]
        cmp bl, 1Fh
        ja .out
        push bx
        mov ecx, 0C0010015h       ; startup FID: bits 24-27, bit 4 of it in bit 19. Every Athlon has this register
        rdmsr
        pop bx
        mov ecx, eax
        shr ecx, 24
        and cl, 0Fh
        shr eax, 15
        and al, 10h
        or cl, al
        mov bh, cl
        xor cl, bl
        test cl, [cs:p_same]
        jz .out
        push bx
        mov al, [cs:p_findex]
        out 72h, al
        in al, 73h
        or al, [cs:p_flag]
        call cmput
        pop bx
        inc byte [W:v_tried]
        mov al, bl
        or al, 20h                ; forced attempt: works on every CPU that can switch
        mov dx, PM + 2Fh
        out dx, al
        call fidchg
        in al, dx                 ; only if the CPU runs at the new FID now
        cmp al, bl
        jne .out

        ; The BIOS measured the CPU clock before the switch and shows it later (Setup, summary screen): MHz x new / old multiplier
        push es
        movzx di, bh
        movzx cx, byte [cs:di+fidmult]
        movzx di, bl
        movzx ax, byte [cs:di+fidmult]
        mov si, [cs:v_mhz]
        test si, si
        jz .shown
%ifndef AMI
        add si, [cs:SAVED_BP]
%ifndef PMODE
        mov es, [cs:SAVED_SS]
%else
        movzx esi, si             ; POST runs in real mode, so its SS is a segment
        movzx edi, word [cs:SAVED_SS]
        shl edi, 4
        add esi, edi
        push FLAT_SEL
        pop es
%define si esi
%endif
        mul word [es:si]
        cmp dx, cx                ; more than a word can hold: not a clock
        jae .shown
        div cx
        mov [es:si], ax
%ifdef PMODE
%undef si
%endif
%else
        push 0F000h
        pop es
        mov di, ax
        call .clock               ; the rounded clock, then the measured one
        inc si
        inc si
        mov ax, di
        call .clock
%endif
.shown: pop es
        jmp .out

.second:
        shr byte [W:v_tried], 1
        jnc .out
%ifndef AMI
        call cmsum
        jne .out
%endif
        mov al, [cs:p_findex]
        out 72h, al
        in al, 73h
.clear: mov ah, [cs:p_flag]
        not ah
        and al, ah
        call cmput
.out:
%ifdef PMODE
        pop ds
%endif
        popad
        ret

%ifdef AMI
.clock: mul word [es:si]
        cmp dx, cx
        jae .same
        div cx
        mov [es:si], ax
.same:  ret

cmput:                            ; AL -> the mark's CMOS byte, and its change to the sum in p_check (high byte) and p_check + 1
        mov dl, al
        mov al, [cs:p_findex]
        out 72h, al
        in al, 73h
        mov dh, al
        mov al, [cs:p_findex]
        out 72h, al
        mov al, dl
        out 73h, al
        mov al, [cs:p_check]
        out 72h, al
        in al, 73h
        mov bh, al
        mov al, [cs:p_check]
        inc ax
        out 72h, al
        in al, 73h
        mov bl, al
        movzx ax, dl
        add bx, ax
        mov al, dh
        sub bx, ax
        mov al, [cs:p_check]
        out 72h, al
        mov al, bh
        out 73h, al
        mov al, [cs:p_check]
        inc ax
        out 72h, al
        mov al, bl
        out 73h, al
        ret
%else
cmput:                            ; AL -> the mark's CMOS byte, and the checksum to match
        mov dl, al
        mov al, [cs:p_findex]
        out 72h, al
        mov al, dl
        out 73h, al
        call cmsum
        mov al, [cs:p_check]
        out 72h, al
        mov al, bh
        out 73h, al
        mov al, [cs:p_check]
        inc ax
        out 72h, al
        mov al, bl
        out 73h, al
        ret

cmsum:                            ; BX = sum of the bank, ZF = 1 if the stored one is the same; uses AX, DL
        xor bx, bx
        mov dl, [cs:p_first]
.add:   mov al, dl
        out 72h, al
        in al, 73h
        mov ah, 0
        add bx, ax
        inc dx
        cmp dl, [cs:p_check]
        jb .add
        mov al, dl
        out 72h, al
        in al, 73h
        mov ah, al
        inc dx
        mov al, dl
        out 72h, al
        in al, 73h
        cmp ax, bx
        ret

%endif

v_mhz:                            ; where POST keeps the CPU clock in MHz, relative to its BP (MultiplierPost.cs finds it), 0 = unknown
        dw 0
%endif

%ifdef AMI
; ---------------------------------------------------------------------------
; Host for AMI BIOSes (Core/MultiplierAmi.cs). The numbers are those of the ASRock K7NF2-RAID. There the SMM entry calls a list of handlers (the $SMIxx records of
; SMI_STRUCSEG) until one returns AX = 0. POST puts $SMIED (command DEh) first and always switches it on; its record points to
; amientry, which takes B0h and 60h-7Fh, lifts the limits at the command that turns ACPI on (E1h, filled in from the ACPI table; the BIOS's own handler then does the rest) and passes
; everything else on.
; SMBASE is 98000h. With CS = A000h = SMBASE + 8000h the save state is at offset 7Exxh/7Fxxh, as on Award. The stack of the BIOS
; (A760:0800 down) is in the same 64 KB and is used through SS = A000h. PM = 4100h: ports 412Eh/412Fh.
a_next:                           ; the BIOS's own handler (MultiplierAmi.cs fills it in)
        dd 0
a_stack dd 0

amientry:
        push ax
        push dx
        mov dx, PM + 1            ; an SMI from the command port: status and enable bit
        in al, dx
        test al, 04h
        jz amientry.pass
        mov dx, PM + 5
        in al, dx
        test al, 04h
        jz amientry.pass
        mov dx, PM + 2Eh
        in al, dx
        mov dx, fidchg
        cmp al, 0B0h
        je amientry.own
%ifdef SETUP
        mov dx, postcmd
        cmp al, 0B1h              ; from POST, twice (MultiplierAmi.cs)
        je amientry.own
%endif
a_acpi:                           ; the command that turns ACPI on, filled in by MultiplierAmi.cs
        cmp al, 0E1h
        je amientry.acpi
        and al, 0E0h
        cmp al, 60h
        jne amientry.pass
        mov dx, fidcmd
amientry.own:
        call a_run
        mov dx, PM + 1            ; clear the status as the BIOS does
        mov al, 04h
        out dx, al
        out dx, al
        dec dx
        mov al, 01h
        out dx, al
        pop dx
        pop ax
        xor ax, ax                ; done
        retf
amientry.acpi:
        mov dx, acpion
        call a_run
amientry.pass:
        pop dx
        pop ax
        jmp far [cs:a_next]

a_run:                            ; call DX with SS = CS and the same stack
        mov [W:a_stack], sp
        mov [W:a_stack+2], ss
        mov ax, cs
        sub ax, [cs:a_stack+2]
        shl ax, 4                 ; linear distance from SS to CS, negative: SS is above CS
        neg ax
        add ax, sp
        push cs
        pop ss
        mov sp, ax
        call dx
        lss sp, [cs:a_stack]
a_ret:                            ; v_acpi leads here too
        ret
%endif

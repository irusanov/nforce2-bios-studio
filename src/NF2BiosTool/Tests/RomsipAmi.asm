; ROMSIP table settings on AMI images (Core/RomsipAmi.cs): called by POST at checkpoint 90h, in front of the late register
; writes. Runs in the SMM memory behind the records of the SMI handlers, which POST has open then, at offset 0 of its own
; segment. Assembled by Tests/GenerateRomsipAmi.py into Core/RomsipAmi.g.cs.
;
; The flash sector FFFFE000h holds the four tables at C00h, one per FSB strap, and otherwise zeros. The Studio puts there
; when such settings are in the image:
;   000 dword that keeps the sum of the sector the same, 004 "$NFR", 008 version
;   009 number of stored tables (profiles) a setting can choose
;   010 the tables of the straps 133, 166 and 200 MHz as they were, every bit inverted so that nothing takes them for tables
;   310 bytes 10h-FFh of the stored tables, inverted too
; Here those three are made again from the copies and the settings in CMOS. When the flash holds something else, the sector is
; written with the BIOS's own flash code, read back, and the board restarts with a reset, which loads the new table. The table
; for 100 MHz never changes.
bits 16
org 0

SECTOR  equ 0FFFFE000h
SIZE    equ 1000h
LIVE    equ 0D00h               ; the three tables in the sector
COPIES  equ 10h
COUNT   equ 9
STORED  equ 310h

P_OPEN  dw 0, 0F000h            ; far functions of the BIOS: flash writes on, chip detected
P_CALL  dw 0, 0F000h            ; BP = place of the function, ESI = flash, EDI = data, ECX = size
P_CHIP  dw 0                    ; the functions for chips with 4 KB sectors: +2 erase, +4 program
P_FOUND dw 0                    ; where the BIOS keeps those of the detected chip
P_UNIT  dw 0                    ; where it keeps the sector size
P_BUF   dw 0                    ; room for the sector
P_LIST  dw 0                    ; settings as in RomsipOverride4.asm

entry:
        pushad
        push ds
        push es
        push fs
        push gs
        pushf
        cli
        cld
        ; DS and ES = 0 with 4 GB limits
        mov ax,cs
        mov ds,ax
        movzx eax,ax
        shl eax,4
        movzx ebx,word [P_BUF]
        add ebx,eax
        mov [buffer],ebx
        add eax,gdt
        mov [gdtr+2],eax
        o32 sgdt [oldgdt]
        o32 lgdt [gdtr]
        mov eax,cr0
        or al,1
        mov cr0,eax
        jmp short $+2
        mov bx,8
        mov ds,bx
        mov es,bx
        and al,0FEh
        mov cr0,eax
        jmp short $+2
        o32 lgdt [cs:oldgdt]
        call flat

        cmp dword [dword SECTOR+4],'$NFR'       ; flashed without the boot block: nothing to do
        jne near done
        cmp byte [dword SECTOR+8],1
        jne near done

        mov esi,SECTOR
        call sum
        mov [cs:total],edx
        mov esi,SECTOR
        mov edi,[cs:buffer]
        mov ecx,SIZE/4
        a32 rep movsd
        mov esi,[cs:buffer]
        lea edi,[esi+LIVE]
        add esi,COPIES
        mov cx,3*100h/4
        call unpack

        mov si,[cs:P_LIST]
.entry: mov al,[cs:si]
        mov ah,0
        or al,al
        jz .sum
        push ax
        call setting
        pop ax
        add si,ax
        jmp short .entry

.sum:   mov esi,[cs:buffer]
        push esi
        call sum
        pop esi
        sub edx,[cs:total]
        sub [esi],edx
        call same
        je near done

        ; the flash code of the BIOS, only for chips with 4 KB sectors
        push word 0F000h
        pop gs
        call far [cs:P_OPEN]
        mov si,[cs:P_CHIP]
        mov di,[cs:P_FOUND]
        cmp [gs:di],si
        jne done
        mov di,[cs:P_UNIT]
        cmp word [gs:di],SIZE
        jne done
        mov cx,8
.write: push cx
        mov ax,2
        call flash
        mov ax,4
        call flash
        call same
        je .good
        ; a chip that takes no writes still has all of it
        mov esi,SECTOR
        call sum
        pop cx
        cmp edx,[cs:total]
        je done
        loop .write
        call alarm
        jmp short done
.good:  mov dx,0CF9h            ; as the boot block restarts
        mov al,2
        out dx,al
        mov al,6
        out dx,al
.halt:  hlt
        jmp short .halt

done:   popf
        pop gs
        pop fs
        pop es
        pop ds
        popad
        retf

flat:   xor bx,bx
        mov ds,bx
        mov es,bx
        ret

; AX = 2 erase, 4 program
flash:  call flat
        mov bp,[cs:P_CHIP]
        add bp,ax
        mov esi,SECTOR
        mov edi,[cs:buffer]
        mov ecx,SIZE
        call far [cs:P_CALL]
        cld
        cli
        ret

; ZF = the flash holds the buffer
same:   call flat
        mov esi,SECTOR
        mov edi,[cs:buffer]
        mov ecx,SIZE/4
        a32 repe cmpsd
        ret

; EDX = sum of the dwords at ESI
sum:    call flat
        xor edx,edx
        mov cx,SIZE/4
.next:  a32 lodsd
        add edx,eax
        loop .next
        ret

; the setting at CS:SI into the three tables
setting:
        mov al,[cs:si+1]
        call cmos
        and al,[cs:si+2]
        mov cl,[cs:si+3]
        shr al,cl
        jz .off                 ; Auto
        movzx ebx,al
        mov cl,[cs:si+4]
        or cl,cl
        jz .typed
        cmp bl,cl
        ja .off
        dec bx
        test byte [cs:si+6],2
        jnz .gates
        add bx,bx
        mov bx,[cs:si+bx+16]
        jmp short .gates
.typed: test byte [cs:si+6],4
        jz .gates
        cmp bl,1
        jne .gates
        dec bx

.gates: mov cl,[cs:si+7]        ; the parent settings
        mov ch,0
        jcxz .value
        mov al,6
        mul cl
        mov di,si
        sub di,ax
        mov al,[cs:si]
        mov ah,0
        add di,ax
.gate:  mov al,[cs:di]
        inc al
        call cmos
        mov ah,al
        mov al,[cs:di]
        call cmos
        and ax,[cs:di+2]
        push cx
        bsf cx,[cs:di+2]
        shr ax,cl
        pop cx
        cmp ax,[cs:di+4]
        mov al,1
        jb .test
        mov al,2
        je .test
        mov al,4
.test:  test [cs:di+1],al
        jz .off
        add di,6
        loop .gate

.value: cmp byte [cs:si+5],0    ; offset 0: the setting that chooses a stored table, first in the list
        je .choose
        imul ebx,[cs:si+12]
        mov ecx,[cs:si+8]
        and ebx,ecx
        not ecx
        movzx eax,byte [cs:si+5]
        mov edi,[cs:buffer]
        lea edi,[edi+eax+LIVE]
        mov dx,3
.table: push edi
        push ax
.row:   and [edi],ecx
        or [edi],ebx
        test byte [cs:si+6],1
        jz .next
        add edi,8
        add al,8
        jnc .row
.next:  pop ax
        pop edi
        add edi,100h
        dec dx
        jnz .table
.off:   ret

; the stored table EBX (1 = first) in place of the three, except bytes 00-0Fh (FSB) and 50-57h (board)
.choose:
        mov edi,[cs:buffer]
        cmp bl,[edi+COUNT]
        ja .off
        push si
        dec bx
        imul ebx,ebx,0F0h
        lea ebp,[edi+ebx+STORED]
        add edi,LIVE+10h
        mov dx,3
.copy:  mov esi,ebp
        mov cx,40h/4
        call unpack
        add esi,8
        add edi,8
        mov cx,0A8h/4
        call unpack
        add edi,10h
        dec dx
        jnz .copy
        pop si
        ret

unpack: a32 lodsd
        not eax
        a32 stosd
        loop unpack
        ret

; AL = CMOS byte AL
cmos:   out 72h,al
        jmp short $+2
        in al,73h
        ret

; the sector is damaged: beeps for some seconds, then POST goes on, so that the BIOS can be flashed again
alarm:  mov al,0B6h
        out 43h,al
        mov ax,1193
        out 42h,al
        mov al,ah
        out 42h,al
        mov bx,12
.beep:  in al,61h
        xor al,3
        out 61h,al
        mov cx,0C000h
.wait:  in al,61h               ; bit 4 changes every 15 us
        and al,10h
        cmp al,ah
        je .wait
        mov ah,al
        loop .wait
        dec bx
        jnz .beep
        in al,61h
        and al,0FCh
        out 61h,al
        ret

align 8
gdt     dq 0
        dw 0FFFFh, 0, 9200h, 0CFh
gdtr    dw 0Fh
        dd 0
oldgdt  dw 0
        dd 0
buffer  dd 0
total   dd 0
        dw entry                ; for the generator, cut off

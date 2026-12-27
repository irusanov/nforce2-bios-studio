; ROMSIP profile + table settings hook for EPoX (Core/RomsipEpox.cs). Runs at the end of awardext.rom, segment 1000h: the E000
; half of these BIOSes has no room for it. Both callers have awardext loaded there: the Save & Exit check runs from it, and
; the update during POST calls it.
; Assembled by Tests/GenerateRomsipEpox.py into Core/RomsipEpox.g.cs. The generator finds the absolute words by assembling at
; two origins, so keep every absolute reference a 16-bit word.
;
; The list (P_OV) has the format that RomsipOverride.asm describes, and SHARED means the same as there. Different from that code:
;   - both hooks are far calls into this segment, tables below 64 KB are read from E000h;
;   - the flash read routine counts dwords. BANKED: ESI bits 0-3 are the bank (512 KB), otherwise ESI is the plain address;
;   - the update is requested with bit 0 of [bp+0C8h];
;   - the BIOS only works out the slot pointer during an update, so the check finds the slot itself;
;   - reads of the upper CMOS bank are followed by "out 0EBh", as in these BIOSes.
bits 16
%ifndef ORGIN
%define ORGIN 0
%endif
org ORGIN

P_STRAP dw 0            ; awardext routine that returns the strap bit of F0h in BL
P_READ  dw 0            ; flash read routine (F000)
        dw 0
P_IDX   db 0            ; profile selector
P_MASK  db 0
P_SHIFT db 0
P_N     db 0
P_PTRS  dw 0            ; flash pointers of the profiles
P_SKIP  dw 0            ; kept-dword bitmap
P_STOCK dw 0            ; the BIOS's own tables
P_COUNT dw 0
P_OV    dw 0            ; entry list
        dw body, check  ; entry points for the builder

STAGED equ 1            ; read modes: AH
ZERO   equ 2
SAVED  equ 3

; POST, before Award's rep movsb: ES:DI = slot buffer, DS:SI = the BIOS's table. Leaves the finished table in
; the buffer and DS:SI = ES:DI, so the copy that follows changes nothing.
body:
        pushad
        push ds
        mov ah,STAGED
        call selected
        jnc .stock
        call profile
        movzx edi,di
        mov ecx,100h
        call flash
        jmp short .patch
.stock: push di
        mov cx,80h
        cld
        rep movsw
        pop di
.patch: mov ah,STAGED
        xor bx,bx
        mov cx,100h
        call patch
        pop ds
        popad
        push es
        pop ds
        mov si,di
        mov ecx,100h
        retf

; Save & Exit, in place of "popad / pop es" at the end of Award's check.
check:  jnz .flag               ; ZF = 0: the BIOS's own comparison found a change
        mov ah,STAGED
        call selected
        jnc .auto
        call profile
        mov ah,STAGED
        call hash
        push edx
        call slot
        mov ah,0
        call hash
        pop eax
        cmp eax,edx
        jne .flag
        jmp .done

.auto:  mov ah,SAVED            ; leaving a profile
        call selected
        jc .flag
        xor cx,cx               ; CL = any override active
        mov si,[cs:P_OV]
.next:  cmp byte [cs:si],0
        je .same
        mov ah,SAVED
        call value
        sbb bl,bl
        push edx
        mov ah,STAGED
        call value
        sbb bh,bh
        pop eax
        cmp bl,bh
        jne .flag               ; an override was switched on or off
        cmp eax,edx
        jne .flag               ; or changed
        inc bh                  ; FFh = inactive
        or cl,bh
        mov bl,[cs:si]
        mov bh,0
        add si,bx
        jmp short .next
.same:  push cx
        call slot
        mov ah,0
        call hash
        mov edi,edx
        mov ah,STAGED
        call scan
        pop cx
        jc .done                ; one of the BIOS's tables with these overrides
        jcxz .rest
        jmp short .flag

.rest:  call slot               ; nothing selected: look for a slot that still carries overrides or a profile
        mov ah,ZERO
        call hash
        mov edi,edx
        call scan
        jc .flag
        mov cl,[cs:P_N]
        mov ch,0
        jcxz .done              ; no profiles
        mov bx,[cs:P_PTRS]
.prof:  mov esi,[cs:bx]
        call hash
        cmp edx,edi
        je .flag
        add bx,4
        loop .prof
        jmp short .done
.flag:  or byte [bp+0C8h],1
.done:  retf

; AL = profile - 1, CF = 1 when one is selected (AH = read mode)
selected:
        push bx
        push cx
        mov bl,[cs:P_IDX]
        call cmos
        and al,[cs:P_MASK]
        mov cl,[cs:P_SHIFT]
        shr al,cl
        dec al
        cmp al,[cs:P_N]
        pop cx
        pop bx
        ret

profile:                        ; ESI = flash pointer of profile AL
        mov bl,al
        mov bh,0
        shl bx,2
        add bx,[cs:P_PTRS]
        mov esi,[cs:bx]
        ret

; ESI = the slot the chipset loads for the user's settings. The BIOS only works it out during an update, so do the same here:
; the pointer at FFE4h or FFECh of the top bank, by a strap bit of F0h that depends on the chipset revision.
slot:   push ds
        push es
        push eax
        push bx
        push ecx
        push edx
        push edi
        push word 3000h
        pop es
        xor edi,edi
%ifdef BANKED
        mov esi,0FFFFFFE7h
%else
        mov esi,0FFFFFFE0h
%endif
        mov ecx,10h
        call flash
        push cs
        call [cs:P_STRAP]        ; awardext's own routine: BL = the strap bit
        mov eax,800000F0h
        mov dx,0CF8h
        out dx,eax
        mov dl,0FCh
        in al,dx
        mov di,4
        test al,bl
        jz .user
        mov di,0Ch
.user:  mov esi,[es:di]
        and si,0FFF0h
        pop edi
        pop edx
        pop ecx
        pop bx
        pop eax
        pop es
        pop ds
        ret

; CF = 1 when one of the BIOS's tables, patched as AH says, has the hash EDI
scan:   mov cx,[cs:P_COUNT]
        movzx esi,word [cs:P_STOCK]
.next:  call hash
        cmp edx,edi
        je .hit
        add esi,100h
        loop .next
        clc
        ret
.hit:   stc
        ret

; Copies ECX flash bytes from ESI to ES:DI through the BIOS's own routine. Keeps everything.
flash:  pushad
        shr ecx,2               ; the routine counts dwords
        push ds
        push es
        push cs
        push word .back
        push word [cs:P_READ]
        jmp 0E000h:8000h
.back:  pop es
        pop ds
        popad
        ret

; EDX = hash of the table at ESI (flash pointer, or an E000 offset when the upper half is 0), patched as AH says
; (0 = not at all), kept dwords left out. Works in 32-byte pieces at 3000:0, the area Award's check uses.
hash:   push eax
        push ebx
        push ecx
        push esi
        push edi
        push ds
        push es
        push word 3000h
        pop es
        xor edx,edx
        xor bx,bx
.piece: push edx
        push esi
        xor edi,edi
        test esi,0FFFF0000h
        jz .rom
        push word 0
        pop ds
%ifdef BANKED
        or si,7
%endif
        mov ecx,20h
        call flash
        jmp short .got
.rom:   push word 0E000h
        pop ds
        mov cx,10h
        cld
        rep movsw
        xor di,di
.got:   test ah,ah
        jz .plain
        mov cx,20h
        call patch
.plain: pop esi
        pop edx
        mov di,bx
        shr di,5
        add di,[cs:P_SKIP]
        mov al,[cs:di]
        xor di,di
.dword: shr al,1
        jc .kept
        rol edx,5
        xor edx,[es:di]
        imul edx,edx,9E3779B1h  ; without this the same change in all 16 multiplier rows can cancel out
.kept:  add di,4
        cmp di,20h
        jb .dword
        add esi,20h
        add bx,20h
        cmp bx,100h
        jb .piece
        pop es
        pop ds
        pop edi
        pop esi
        pop ecx
        pop ebx
        pop eax
        ret

; Applies the overrides to the piece of a table at ES:DI that starts at table offset BX and is CX bytes long
patch:  pushad
        add cx,bx
        mov si,[cs:P_OV]
.next:  cmp byte [cs:si],0
        je .done
        push bp
        push di
        call value
        mov ebp,edi
        pop di
        jc .skip
        not ebp
        push ax
        mov al,[cs:si+3]
        and ax,0FCh
.row:   cmp ax,bx
        jb .step
        cmp ax,cx
        jae .step
        push di
        sub di,bx
        add di,ax
        and [es:di],ebp
        or [es:di],edx
        pop di
.step:  test byte [cs:si+3],1
        jz .out
        add ax,8
        cmp ax,100h
        jb .row
.out:   pop ax
.skip:  pop bp
        mov dl,[cs:si]
        mov dh,0
        add si,dx
        jmp short .next
.done:  popad
        ret

; EDX = the bits entry CS:SI puts in the table and EDI = the bits it replaces; CF = 1 and EDX = 0 when it is Auto,
; invalid or switched off
; (AH = ZERO: no bits for any entry, CF = 0)
value:  xor edx,edx
        push ax
        push bx
        push cx
        push si
        mov al,0
        cmp ah,ZERO
        je .low
        mov bl,[cs:si+1]
        call cmos
        mov cl,[cs:si+2]
        and al,cl
        jz .no
.align: shr cl,1
        jc .low
        shr al,1
        jmp short .align
.low:   mov dl,al
        mov bl,[cs:si+3]
        mov cl,[cs:si+4]        ; shifts use the low 5 bits
        mov ch,cl
        add si,5
        shr ch,5
        jz .shape
        dec ch
        jnz .list
        cmp dl,1
        jne .shape
        dec dx
        jmp short .shape
.list:  mov bh,[cs:si]
        inc si
        cmp dl,bh
        ja .no
        dec dx
        dec ch
        jz .shape
        push ax
        push bx
        mov al,bh
        mov ah,0
        mov bx,dx
        dec ch
        jz .byte
        add bx,bx
        add ax,ax
        mov dh,[cs:bx+si+1]
.byte:  mov dl,[cs:bx+si]
        add si,ax
        pop bx
        pop ax
.shape: cmp ah,ZERO
        jne .bits
        xor edx,edx             ; a list read an option before its first one
.bits:  test bl,2
        jnz .long
        push cx
        mov cl,[cs:si]
        or edi,byte -1
        shl edi,cl
        not edi
        pop cx
        shl edi,cl
        shl edx,cl
        and edx,edi
%ifdef SHARED
        mov cx,1
        jmp short .shared
%else
        jmp short .yes
%endif
.long:  mov edi,[cs:si]
        imul edx,[cs:si+4]
        and edx,edi
%ifndef SHARED
        cmp ah,ZERO
        je .yes
%endif
        mov cl,[cs:si+8]
        mov ch,0
        add si,9
%ifdef SHARED
        inc cx                  ; one more, for the shared gate
.shared: cmp ah,ZERO
        je .yes
.gate:  dec cx
        js .yes
        jnz .own
        mov si,[cs:P_OV]
        sub si,6
.own:
%else
.gate:  jcxz .yes
%endif
        push cx
        mov bl,[cs:si]
        inc bl
        call cmos
        mov ch,al
        dec bl
        call cmos
        mov cl,al
        mov bx,[cs:si+2]
        and cx,bx
.galign: test bl,1
        jnz .glow
        shr bx,1
        shr cx,1
        jmp short .galign
.glow:  cmp cx,[cs:si+4]
        mov cl,0
        jb .cmp
        mov cl,1
        je .cmp
        inc cx
.cmp:   mov al,[cs:si+1]
        shr al,cl
        pop cx
        test al,1
        jz .no
        add si,6
%ifndef SHARED
        dec cx
%endif
        jmp short .gate
.no:    xor edx,edx
        stc
        jmp short .pop
.yes:   clc
.pop:   pop si
        pop cx
        pop bx
        pop ax
        ret

; AL = CMOS byte BL: the Setup copy at [bp], or the RTC when AH = SAVED
cmos:   cmp ah,SAVED
        je .rtc
        push si
        push bx
        mov bh,0
        mov si,bx
        mov al,[bp+si]
        pop bx
        pop si
        ret
.rtc:   push dx
        mov al,bl
        mov dx,70h
        test al,al
        jns .port
        mov dl,72h
.port:  out dx,al
        out 0EBh,al
        inc dx
        in al,dx
        pop dx
        ret

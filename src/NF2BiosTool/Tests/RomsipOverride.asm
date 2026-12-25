; ROMSIP profile + table overrides (Core/RomsipOverrides.cs). Runs in the system BIOS's E000 half.
; Assembled by Tests/GenerateRomsipOverride.py into Core/RomsipOverride.g.cs. The generator finds the absolute
; words by assembling at two origins, so keep every absolute reference a 16-bit word.
;
; Entry list (P_OV), ended by a zero byte:
;   +0 size of the entry, +1 CMOS index, +2 mask, +3 table offset (dword aligned) | 1 = repeat for every 8-byte
;   multiplier row to the end | 2 = long form, +4 shift (bits 0-4) | kind << 5, then
;   the option data by kind: 0 = the value itself, 1 = the value itself but 1 writes 0, 2 = db highest option (option n is
;   value n-1), 3 = db options, then a byte each, 4 = db options, then a word each
;   the bits it writes: db width (value << shift), or in the long form dd write mask, dd multiplier, db gates, then
;   gates: db index, db allowed (1 below, 2 equal, 4 above), dw mask, dw value
; With SHARED defined (version 6 of the block) the 6 bytes in front of the list are a gate that every entry has, after the
; gates of its own. Without SHARED the code is version 5, for lists whose entries do not all have the same parent.
; RomsipOverride4.asm is the previous form, kept to read images that carry it.
bits 16
%ifndef ORGIN
%define ORGIN 0
%endif
org ORGIN

P_SLOT  dw 0            ; variable that holds the live slot pointer
P_READ  dw 0            ; flash read routine (F000)
P_FLAG  dw 0            ; routine that requests the update (CMOS FAh/FBh)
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
        ret

; Save & Exit, in place of "popad / pop es" at the end of Award's check.
check:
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
        mov bx,[cs:P_PTRS]
.prof:  mov esi,[cs:bx]
        call hash
        cmp edx,edi
        je .flag
        add bx,4
        loop .prof
        jmp short .done
.flag:  call [cs:P_FLAG]
.done:  popad
        pop es
        pop ds
        ret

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

slot:   mov bx,[cs:P_SLOT]
        mov esi,[cs:bx]
        and si,0FFF0h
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
        or si,7
        mov ecx,20h
        call flash
        jmp short .got
.rom:   push cs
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
        jmp short $+2
        inc dx
        in al,dx
        pop dx
        ret

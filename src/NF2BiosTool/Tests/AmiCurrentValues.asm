; Current values on AMI setup pages (Core/AmiCurrentValues.cs). Goes behind the Setup Client (part 04h), in its segment, and is
; called in place of the client's function that draws the frame of a setting: first that one, then the value the chipset runs with
; as "(8)", just left of the setting's own value.
; Assembled by Tests/GenerateAmiCurrentValues.py into Core/AmiCurrentValues.g.cs, which also lists the words that need the
; address of this part added.
;
; ESI = the client's record of the line: +1 left column, +2 row, +5 state, +22h flags (2 = visible), +4Dh record of the value's
; frame (+1 its left column), +55h the item in the setup data. DS is flat, CS:[11h] the segment of the setup data.
bits 16
%ifndef BASE
%define BASE 0
%endif
org BASE

        db '$NFV', 1
P_SHOW  db 0                    ; 1 in the preview: question marks for the values
P_SIZE  dw 0                    ; of the whole part
P_OLD   dw 0                    ; size of the client without it
P_DRAW  dw 0                    ; the client's own function
P_POS   dw 0                    ; cursor to row DH, column DL
P_PUT   dw 0                    ; prints AL in colour AH
P_COLOR dw 0                    ; colour AH of a line type AL in state AH
P_LIST  dw 0                    ; entries: CMOS field, dword address, word mask, shift, format, word labels; field 0 = end

entry:
        call [cs:P_DRAW]
        pushf
        pushad
        push ds
        push es
        cld
        test word [esi+22h],2
        jz near .done
        mov edi,[esi+55h]
        mov es,[cs:11h]
        mov al,[es:edi]
        cmp al,1                ; a list
        je .item
        cmp al,6                ; a number
        jne near .done
.item:  mov ax,[es:edi+3]
        mov bx,[cs:P_LIST]
.next:  mov dx,[cs:bx]
        or dx,dx
        jz near .done
        cmp dx,ax
        je .found
        add bx,12
        jmp short .next

.found: mov ah,[esi+5]
        mov al,[esi]
        call [cs:P_COLOR]
        push ax
        mov edi,[esi+4Dh]
        mov dl,[edi+1]
        mov dh,[esi+2]
        mov edi,[esi+55h]
        cmp byte [es:edi],6     ; the frame of a number starts at the blank before "[", that of a list behind it
        je .place
        sub dl,2
.place:
        push dx
        push cs
        pop ds
        push cs
        pop es
        mov di,textend
        dec di
        mov byte [di],')'
        cmp byte [P_SHOW],0
        jne .unknown
        call value
        test byte [bx+9],80h
        jz .number
        mov si,[bx+10]          ; labels: count, then word value, length, text
        mov ch,0
        mov cl,[si]
        inc si
.label: cmp ax,[si]
        mov dl,[si+2]
        mov dh,0
        lea si,[si+3]
        je .text
        add si,dx
        loop .label
        jmp short .number
.text:  mov cx,dx
        sub di,cx
        push di
        rep movsb
        pop di
        jmp short .print

.number:
        mov cl,[bx+9]
        cmp cl,1                ; Command Rate
        jne .base
        inc ax
        dec di
        mov byte [di],'T'
.base:  test cl,20h
        mov cx,10
        jz .digit
        mov cl,16
.digit: xor dx,dx
        div cx
        add dl,'0'
        cmp dl,'9'
        jbe .put
        add dl,7
.put:   dec di
        mov [di],dl
        or ax,ax
        jnz .digit
        jmp short .print

.unknown:
        mov ch,0
        mov cl,[bx+9]
        cmp cl,1
        jne .marks
        dec di
        mov byte [di],'T'
.marks: and cl,1Fh
.mark:  dec di
        mov byte [di],'?'
        loop .mark

.print: dec di
        mov byte [di],'('
        pop dx
        pop ax
        mov cx,textend
        sub cx,di
        sub dl,cl
.char:  mov al,[di]
        call [P_POS]
        call [P_PUT]
        inc di
        inc dl
        loop .char

.done:  pop es
        pop ds
        popad
        popf
        ret

; AX = the value of the entry at BX
value:  mov eax,[bx+2]
        or eax,eax
        jns .table
        call pci
        jmp short .bits
.table: mov eax,800000F0h       ; bits 0 and 3: which table the chipset loaded, 28-31: the row of the multiplier
        call pci
        mov ecx,eax
        mov si,ax
        and ax,1
        shl ax,2
        and si,8
        add si,ax
        movzx esi,si
        push ds
        xor ax,ax
        mov ds,ax               ; keeps its 4 GB limit
        mov esi,[dword 0FFFFFFE0h+esi]
        movzx eax,byte [cs:bx+2]
        test byte [cs:bx+3],1
        jz .row
        shr ecx,28
        shl cx,3
        add al,cl
.row:   and si,0FF00h
        add esi,eax
        mov eax,[esi]
        pop ds
.bits:  mov cl,[bx+8]
        shr eax,cl
        and ax,[bx+6]
        ret

; EAX = the PCI dword at EAX
pci:    pushf
        cli
        push edx
        push ecx
        mov dx,0CF8h
        mov ecx,eax
        in eax,dx
        push eax
        mov eax,ecx
        out dx,eax
        mov dl,0FCh
        in eax,dx
        mov ecx,eax
        pop eax
        mov dl,0F8h
        out dx,eax
        mov eax,ecx
        pop ecx
        pop edx
        popf
        ret

text    times 24 db 0
textend:
%ifdef LAST
        dw entry
%endif

; Tabs for the classic Award 6.00PG setup (Core/ClassicTabs.cs). Appended to awardext.rom at a 16-byte boundary.
; The tabs are the pages one level below the main menu; the main menu itself is no longer drawn. The tab switch that
; ASUS uses is still called from the key loop of these BIOSes, but it is an empty stub: it jumps here now.
;
; Assembled by GenerateClassicTabs.py. The lower-case v symbols are offsets in the setup's stack frame, the a symbols
; are addresses in awardext.rom, the w symbols routines there that are used as values; ClassicTabs.cs finds them in the image and fills them in.
; WIDE: layout words with 6 page bits (Abit uGuru boards) instead of 5.
bits 16
org ORIGIN
%ifdef WIDE
SH   equ 6
%else
SH   equ 5
%endif
PAGE equ (1<<SH)-1
MASK equ PAGE<<SH               ; the page one level up: 0 on the main menu
ENTRY equ 3                     ; page byte, pointer to the label

  jmp near switch
  jmp near title
  jmp near first
  jmp near arrows
  jmp near escq
        db "NF2TABS",1
        dw 0,0,0                ; start and end of the tab table, undo data (filled in by ClassicTabs.cs)
  jmp near bar                  ; after the header: images converted before this one was added keep the same layout up to here

; Draws the value of a page's line, then the bar of the selected line: these BIOSes only mark the value, and nothing on
; lines without one (defaults, password, save, exit). bx = the item record in F000.
; Date, time and the like have several fields side by side in one row (record flag 40h). There only the field is marked,
; a bar would hide which one it is. The leftmost cell tells whether a row has the bar.
FIRSTCOL equ 1
WIDTH equ 51                    ; up to the scroll bar
bar:    pusha
        call aVALUE
        popa
        pusha
        push ds
        push es
        push word [bp+vATTR]
        push word [bp+vCURSOR]
        call aPLACE             ; column and row of the line
        mov ax,wLABEL
        call ax
        mov dl,[bp+vATTR]       ; dl = colour of a label, dh = of the selected value
        mov ax,wSELECTED
        call ax
        mov dh,[bp+vATTR]
        mov al,160
        mul byte [bp+vCURSOR+1]
        add ax,FIRSTCOL*2+1
        mov di,ax
        push 0B800h
        pop es
        mov cx,WIDTH
        cmp bx,[bp+vCURRENT]
        jne .off
        push 0F000h
        pop ds
        test byte [bx],40h
        jnz .off
.on:    mov [es:di],dh
        inc di
        inc di
        loop .on
        jmp short .x
.off:   cmp [es:di],dh
        jne .x
.cell:  cmp [es:di],dh
        jne .keep
        mov [es:di],dl
.keep:  inc di
        inc di
        loop .cell
.x:     pop word [bp+vCURSOR]
        pop word [bp+vATTR]
        pop es
        pop ds
        popa
        ret

; Left/Right on a tab. CF=1 makes the key loop draw the new page.
switch: mov byte [bp+vFLAG],0
        call level1
        jnz .no
        mov ax,[bp+vKEY]
        push si
        push bx
        mov bl,[bp+vPAGE]
        and bl,PAGE
        mov si,tabs
.find:  cmp [cs:si],bl
        je .found
        add si,ENTRY
        cmp si,TABEND
        jb .find
        jmp short .none
.found: cmp ax,4D00h
        jne .left
        add si,ENTRY
        cmp si,TABEND
        jb .go
        mov si,tabs
        jmp short .go
.left:  cmp ax,4B00h
        jne .none
        sub si,ENTRY
        cmp si,tabs
        jae .go
        mov si,TABEND-ENTRY
.go:    call open
        mov word [bp+vKEY],0
        mov byte [bp+vFLAG],1
        mov word [bp+vSEL],0
        pop bx
        pop si
        stc
        ret
.none:  pop bx
        pop si
.no:    clc
        ret

; Left/Right don't move the cursor on a tab (ZF=0). Elsewhere the two compares that were here.
arrows: call level1
        jz .tab
        cmp ax,[bp+vLEFT]
        je .x
        cmp ax,[bp+vRIGHT]
.x:     jmp near aARROWS
.tab:   or bp,bp
        jmp near aARROWS

; Opens the tab at si: its page, one level below the main menu.
open:   push eax
        movzx eax,byte [cs:si]
        or ax,8<<SH
        mov [bp+vPAGE],eax
        and al,PAGE
        call aSETPAGE
        pop eax
        ret

; ZF=1: Esc asks to quit (on a tab, and on the main menu as before).
escq:   push eax
        mov eax,[bp+vPAGE]
        shr eax,SH*2
        test ax,3FFh
        pop eax
        ret

; ZF=1: exactly one level below the main menu.
level1: push eax
        mov eax,[bp+vPAGE]
        and eax,7FFFFFFFh
        shr eax,SH
        cmp eax,byte 8
        pop eax
        ret

; Setup start: straight to the first tab.
first:  call aFIRST
        push si
        mov si,tabs
        call open
        pop si
        ret

; Title line: the tab bar on a tab, the title of the page below.
title:  call level1
        jz .bar
        push ds
        push bx
        test word [bp+vPAGE],MASK
        jmp near aTITLE
.bar:   pusha
        mov word [bp+vCURSOR],0101h
        mov si,tabs
.next:  mov al,[cs:si]
        mov ah,[bp+vPAGE]
        and ah,PAGE
        push word [bp+vATTR]
        cmp al,ah
        jne .draw
        ror byte [bp+vATTR],4
.draw:  mov al,' '
        call aPUTC
        push si
        mov si,[cs:si+1]
        call aPUTS
        pop si
        mov al,' '
        call aPUTC
        pop ax
        mov [bp+vATTR],al
        add si,ENTRY
        cmp si,TABEND
        jb .next
        popa
        ret
tabs:                           ; the tab table, the labels and the undo data follow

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
  jmp near frame                ; after that one: images converted before the look of the ASUS setup was added end here
  jmp near keys

%include "SelectionBar.inc"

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

; Page frame, title and key lines as on the ASUS boards: this gives the page's template a replacement, after the full-width
; rows of the title and of the keys got their colour.
frame:  push word [bp+vATTR]
        mov al,3
        mov dx,0000h
        call fill
        mov dx,1718h
        call fill
        pop word [bp+vATTR]
        mov si,page
        ret

; The page's own key lines, printed after the template: title colour instead of role 0.
keys:   mov al,3
        jmp short role

; Rows DH to DL empty, in the colour with the role AL, which stays selected.
fill:   call role
        pusha
        mov bh,[bp+vATTR]
        mov ch,dh
        mov dh,dl
        mov cl,0
        mov dl,79
        mov ax,0600h
        int 10h
        popa
        ret

; Selects the colour with the role AL (0 to 7) of the palette in the system BIOS.
role:   push ds
        push bx
        push word 0F000h
        pop ds
        mov bx,[bp+vCOLORS]
        add bl,al
        adc bh,0
        mov bl,[bx]
        mov [bp+vATTR],bl
        pop bx
        pop ds
        ret

; Setup's own control codes: 12h and 8 colour role 3 and 0, 5 column, row, character(s); 4 another string, 2 a box (last byte: double line).
page:   db 12h, 5
        dw vPLACE               ; column and row of the title, from the BIOS's own
        db 4
        dw 0FFFFh, wHEADER
        db 4
        dw 0FFFFh, wKEYS
        db 8
        db 2,36h,16h,4Fh,16h,0
        db 2,0,2,4Fh,16h,0
        db 2,36h,2,36h,16h,0
        db 2,36h,4,4Fh,4,0
        db 4
        dw 0FFFFh, wITEMHELP
        db 5,36h,2,0C2h
        db 5,36h,16h,0C1h
        db 5,36h,4,0C3h
        db 5,4Fh,4,0B4h
        db 0

; Title line: the tab bar on a tab, the title of the page below.
title:  push word [bp+vATTR]
        push ax
        push dx
        mov al,4
        mov dx,0101h
        call fill
        pop dx
        pop ax
        call .line
        pop word [bp+vATTR]
        ret
.line:  call level1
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
        cmp al,ah
        mov al,4
        jne .draw
        mov al,7
.draw:  call role
        mov al,' '
        call aPUTC
        push si
        mov si,[cs:si+1]
        call aPUTS
        pop si
        mov al,' '
        call aPUTC
        add si,ENTRY
        cmp si,TABEND
        jb .next
        popa
        ret
tabs:                           ; the tab table, the labels and the undo data follow

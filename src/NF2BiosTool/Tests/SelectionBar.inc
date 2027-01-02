; The bar across the selected line, for ClassicTabs.asm and SelectionBar.asm.
; Draws the value of a page's line, then the bar of the selected line: these BIOSes only mark the value, and nothing on
; lines without one (defaults, password, save, exit). bx = the item record in F000.
; Date, time and the like have several fields side by side in one row (record flag 40h). There only the field is marked,
; a bar would hide which one it is. The leftmost cell tells whether a row has the bar.
FIRSTCOL equ 1
WIDTH equ 51                    ; up to the scroll bar
MENUSPLIT equ 40                ; column of the line between the halves of the classic main menu
; The BIOS comes here as well for items of other pages: about once a second it reads the sensors of the hardware monitor, whatever
; page is open. It draws nothing for them then, but their rows are those of other lines on the open page.
bar:    pusha
        call aVALUE
        popa
        call aSHOWN             ; ZF = 1: the item is on the open page
        jz .here
        ret
.here:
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
%ifdef MENU
; The classic main menu has two halves with a blank row between its lines, and the bar fills the half of the line. The place
; above is the one the line would have on a page; the row is worked out as the label routine does it.
        mov cl,WIDTH
        xor si,si
        test word [bp+vPAGE],wMASK
        jnz .page
        mov cl,MENUSPLIT-1
        mov al,[bp+vCURSOR+1]
        sub al,[bp+vTOP]
        cmp al,[bp+vCOUNT]
        jb .left
        sub al,[bp+vCOUNT]
        mov cl,78-MENUSPLIT
        mov si,MENUSPLIT*2
.left:  add al,al
        add al,[bp+vBASE]
        mov [bp+vCURSOR+1],al
.page:
%endif
        mov al,160
        mul byte [bp+vCURSOR+1]
        add ax,FIRSTCOL*2+1
        mov di,ax
        push 0B800h
        pop es
%ifdef MENU
        add di,si
        mov ch,0
%else
        mov cx,WIDTH
%endif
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

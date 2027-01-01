; 16 own colors and bright backgrounds in the Award Setup (Core/SetupPalette.cs). Appended to awardext.rom at a 16-byte
; boundary. Setup's start sets its text mode three times and never again; the last "int 10h / pop ax" became a call to here.
; Assemble: nasm -f bin SetupPalette.asm. ORIGIN is 0, SetupPalette.cs adds the block's place to the word at TableAt.
bits 16
org 0
        jmp near start
        db "NF2DACS",1
        dw 0                    ; length of awardext.rom without this block
        dw 0                    ; the changed place
table:  times 48 db 0           ; red, green, blue of the 16 colors, 0-63
start:  int 10h                 ; the mode set that was here
        cld
        pusha
        mov ax,1003h            ; attribute bit 7 = bright background instead of blinking
        xor bx,bx
        int 10h
        mov si,table
        xor bx,bx
next:   mov ax,1007h            ; BL = color, BH = its DAC register
        int 10h
        push bx
        mov bl,bh
        xor bh,bh
        cs lodsb
        mov dh,al
        cs lodsb
        mov ch,al
        cs lodsb
        mov cl,al
        mov ax,1010h            ; DAC register BX = DH, CH, CL
        int 10h
        pop bx
        inc bx
        cmp bl,16
        jb next
        popa
        push bp                 ; the "pop ax" that was here, from under the return address
        mov bp,sp
        mov ax,[bp+2]
        xchg ax,[bp+4]
        pop bp
        add sp,2
        ret

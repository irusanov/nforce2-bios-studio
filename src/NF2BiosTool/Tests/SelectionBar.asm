; The highlight bar on its own (Core/SelectionBar.cs), for any Award 6.00PG setup: the classic one, and the tabbed one of
; ASUS. Appended to awardext.rom at a 16-byte boundary; the call that draws the value of a line leads here.
; Symbols as in ClassicTabs.asm. Assembled by GenerateClassicTabs.py.
bits 16
org ORIGIN
%define MENU
        jmp near bar
        db "NF2LINE",3         ; version 1 had no bar on the classic main menu, 2 lost the bar when the BIOS read its sensors
        dw 0                    ; length of awardext.rom without this block
        dw 0                    ; the changed place (filled in by SelectionBar.cs)
        db 0,0,0                ; and what was there
%include "SelectionBar.inc"

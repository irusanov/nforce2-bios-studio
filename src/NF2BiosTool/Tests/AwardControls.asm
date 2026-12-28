; 16-bit far entry, DS=CS=2000h, ES=B800h, SS:BP = Setup's CMOS buffer.
; SI points at the 6-byte header, then 16-byte descriptors, then the fixed strings.
; The 4000 bytes before SI hold the host page while the extension page is open.
; The page is drawn like a stock Award page: only the header comes from the host page.
 cld
 .byte 0x0f,0xa0
 mov ax,PALSEG
 mov fs,ax
 mov dx,si
 ; Save the host page: B800:0 -> DS:[H-4000].
 push ds
 push es
 pop ds
 pop es
 mov di,dx
 sub di,4000
 xor si,si
 mov cx,2000
 rep movsw
 push ds
 push es
 pop ds
 pop es
 mov bx,dx
 push word ptr [bx+4]
 call loadvals
 add bx,6
; TABS_BEGIN
 mov bx,[bx+12]
; TABS_END
 mov si,dx
 mov [si+4],bx
mainloop:
 call settle
 call draw
 call readkey
 cmp al,43
 je plus
 cmp al,45
 je minus
 cmp ah,72
 je up
 cmp ah,80
 je down
 cmp ah,73
 je plus
 cmp ah,81
 je minus
 cmp ah,28
 je enter
 cmp ah,1
 je escape
 cmp ah,63
 je previous
 cmp ah,64
 je pass
 cmp ah,65
 je pass
 cmp ah,68
 je pass
; TABS_BEGIN
 cmp ah,75
 je tabkey
 cmp ah,77
 je tabkey
; TABS_END
 jmp mainloop
; Up/Down skip settings their parent greys, like a stock Award page (all greyed: stay put).
up:
 mov si,bx
 mov cx,64
upnext:
 call stepup
 call greybx
 jnc moved
 cmp bx,si
 je moved
 loop upnext
moved:
 call ensure
 jmp mainloop
down:
 mov si,bx
 mov cx,64
downnext:
 call stepdown
 call greybx
 jnc moved
 cmp bx,si
 je moved
 loop downnext
 jmp moved
plus:
 cmp byte ptr [bx+1],0
 je mainloop
 mov si,bx
 call locked
 jc mainloop
 test byte ptr [bx+2],0x20
 jnz plusvisible
 mov al,[bx+6]
 cmp al,[bx+3]
 jb plusone
 mov al,255
plusone:
 inc al
 mov [bx+6],al
 jmp mainloop
; Hidden options (descriptor +2 bit 20h): step through the visible list after the option texts.
plusvisible:
 mov al,[bx+6]
 call optpos
 inc ax
 call optcount
 cmp ax,cx
 jb plusvalue
 xor ax,ax
plusvalue:
 call optval
 mov [bx+6],al
 jmp mainloop
minusvisible:
 mov al,[bx+6]
 call optpos
 call optcount
 cmp ax,cx
 jb minusstep
 mov ax,cx
minusstep:
 test ax,ax
 jnz minusprevious
 mov ax,cx
minusprevious:
 dec ax
 call optval
 mov [bx+6],al
 jmp mainloop
minus:
 cmp byte ptr [bx+1],0
 je mainloop
 mov si,bx
 call locked
 jc mainloop
 test byte ptr [bx+2],0x20
 jnz minusvisible
 mov al,[bx+6]
 cmp al,[bx+3]
 ja minuszero
 test al,al
 jnz minusone
 mov al,[bx+3]
 inc al
minusone:
 dec al
 jmp minusstore
minuszero:
 xor al,al
minusstore:
 mov [bx+6],al
 jmp mainloop
previous:
 call loadvals
 jmp mainloop
enter:
 test byte ptr [bx+7],4
 jnz mainloop
 cmp byte ptr [bx+1],0
 jne enterfield
 mov si,dx
 mov ax,[si+4]
 mov [bx+14],ax
 mov bx,[bx+12]
 mov [si+4],bx
 jmp mainloop
enterfield:
 mov si,bx
 call locked
 jc mainloop
 test byte ptr [bx+7],8
 jz optionbox
 jmp numberbox
escape:
 mov si,[bx+10]
 test si,si
 jz redraw
; TABS_BEGIN
 cmp word ptr [si+10],0
 je redraw
; TABS_END
 mov bx,si
 mov si,dx
 mov ax,[bx+14]
 mov [si+4],ax
 call ensure
 jmp mainloop
pass:
 ; F6, F7 and F10 belong to Award: keep the values, close the page and hand the key over.
 pusha
 mov cx,ax
 mov ah,5
 .byte 0x0f,0xa0
 int 22
 .byte 0x0f,0xa1
 popa
 ; Award clears the BIOS keyboard queue on a full redraw. Resume the
 ; normal key loop instead, after restoring the host video and language.
 mov si,sp
 and word ptr ss:[si+28],0xfffe
 jmp leave
; TABS_BEGIN
tabkey:
 mov si,[bx+10]
 cmp word ptr [si+10],0
 jne mainloop
 cmp ah,75
 jne tabright
 test byte ptr [si+7],1
 jnz tablast
 sub si,16
 jmp tabopen
tablast:
 test byte ptr [si+7],2
 jnz tabopen
 add si,16
 jmp tablast
tabright:
 test byte ptr [si+7],2
 jnz tabfirst
 add si,16
 jmp tabopen
tabfirst:
 test byte ptr [si+7],1
 jnz tabopen
 sub si,16
 jmp tabfirst
tabopen:
 mov bx,[si+12]
 mov si,dx
 mov [si+4],bx
 jmp mainloop
; TABS_END

; Option list: locals [bp] choice, [bp+2] first shown, [bp+4] inner width, [bp+6] rows shown, [bp+8] row/column.
optionbox:
 push bp
 sub sp,12
 mov bp,sp
 mov al,[bx+6]
 call optpos
 cmp ax,0xffff
 jne optionvalid
 xor ax,ax
optionvalid:
 mov [bp],ax
 mov word ptr [bp+2],0
 xor ax,ax
 call optcount
 xor di,di
optionwidth:
 push ax
 mov ax,di
 call optval
 movzx si,al
 imul si,si,30
 add si,[bx+4]
 pop ax
 push cx
 mov cx,30
 call trim
 cmp cx,ax
 jbe optionnarrow
 mov ax,cx
optionnarrow:
 pop cx
 inc di
 loop optionwidth
 add ax,10
 push ax
 mov si,[bx+8]
 mov cx,41
 call trim
 add cx,4
 pop ax
 cmp ax,cx
 jae optiontitle
 mov ax,cx
optiontitle:
 cmp ax,30
 jae optioninner
 mov ax,30
optioninner:
 mov [bp+4],ax
 call optcount
 mov ax,cx
 cmp ax,12
 jbe optionrows
 mov ax,12
optionrows:
 mov [bp+6],ax
 mov cx,[bp+4]
 add cx,2
 mov ax,80
 sub ax,cx
 shr ax,1
 mov ah,al
 mov al,[bp+6]
 add al,5
 neg al
 add al,25
 shr al,1
 mov [bp+8],ax
optionloop:
 mov ax,[bp]
 cmp ax,[bp+2]
 jae optionbelow
 mov [bp+2],ax
optionbelow:
 mov cx,[bp+2]
 add cx,[bp+6]
 cmp ax,cx
 jb optionshow
 sub ax,[bp+6]
 inc ax
 mov [bp+2],ax
optionshow:
 call draw
 call optiondraw
 call readkey
 call optcount
 dec cx
 mov si,[bp]
 cmp ah,1
 je optionclose
 cmp ah,28
 je optionaccept
 cmp ah,72
 jne optiondown
 dec si
 jns optionstore
 mov si,cx
 jmp optionstore
optiondown:
 cmp ah,80
 jne optionpageup
 inc si
 cmp si,cx
 jbe optionstore
 xor si,si
 jmp optionstore
optionpageup:
 cmp ah,73
 jne optionpagedown
 sub si,12
 jns optionstore
optionhome:
 xor si,si
 jmp optionstore
optionpagedown:
 cmp ah,81
 jne optionkeyhome
 add si,12
 cmp si,cx
 jbe optionstore
optionend:
 mov si,cx
 jmp optionstore
optionkeyhome:
 cmp ah,71
 je optionhome
 cmp ah,79
 je optionend
 jmp optionloop
optionstore:
 mov [bp],si
 jmp optionloop
optionaccept:
 mov ax,si
 call optval
 mov [bx+6],al
optionclose:
 add sp,12
 pop bp
 jmp mainloop

optiondraw:
 pusha
 mov ax,[bp+8]
 mov cx,[bp+4]
 add cx,2
 mov ch,[bp+6]
 add ch,5
 mov si,[bx+8]
 call box
 xor cx,cx
optionline:
 cmp cx,[bp+6]
 jae optionlines
 push cx
 mov ax,[bp+8]
 inc al
 add al,cl
 inc ah
 call at
 mov si,cx
 add si,[bp+2]
 mov ah,NORMAL
 cmp si,[bp]
 jne optioncolor
 mov ah,SELECTED
optioncolor:
 mov al,32
 stosw
 push si
 push ax
 mov ax,si
 call optval
 movzx si,al
 pop ax
 imul si,si,30
 add si,[bx+4]
 mov cx,30
 call trim
 push cx
 call puts
 pop cx
 neg cx
 add cx,[bp+4]
 sub cx,5
 mov al,46
 rep stosw
 mov al,91
 stosw
 pop si
 push ax
 mov ax,si
 call optval
 cmp al,[bx+6]
 pop ax
 mov al,32
 jne optionmark
 mov al,254
optionmark:
 stosw
 mov al,93
 stosw
 mov al,32
 stosw
 pop cx
 inc cx
 jmp optionline
optionlines:
 mov ax,[bp+8]
 add ah,[bp+4]
 inc ah
 inc al
 cmp word ptr [bp+2],0
 je optionnoup
 call at
 push ax
 mov al,24
 mov ah,HIGHLIGHT
 stosw
 pop ax
optionnoup:
 add al,[bp+6]
 dec al
 push cx
 call optcount
 mov si,cx
 dec si
 pop cx
 mov cx,[bp+2]
 add cx,[bp+6]
 cmp cx,si
 ja optionnodown
 call at
 push ax
 mov al,25
 mov ah,HIGHLIGHT
 stosw
 pop ax
optionnodown:
 ; Rule and key help under the choices.
 inc al
 mov ah,[bp+9]
 call at
 mov ah,NORMAL
 mov al,195
 stosw
 mov al,196
 mov cx,[bp+4]
 rep stosw
 mov al,180
 stosw
 call strings
 add si,102
 mov cx,20
 mov ax,[bp+8]
 add al,[bp+6]
 add al,2
 call centered
 add si,20
 mov cx,9
 inc al
 call centered
 popa
 ret

; Typed number: locals [bp] digits typed, [bp+2] value.
numberbox:
 push bp
 sub sp,12
 mov bp,sp
 mov word ptr [bp],0
 mov word ptr [bp+2],0
 mov si,[bx+8]
 mov cx,41
 call trim
 add cx,6
 cmp cx,40
 jae numberwide
 mov cx,40
numberwide:
 mov [bp+4],cx
 sub word ptr [bp+4],2
 mov ax,80
 sub ax,cx
 shr ax,1
 mov ah,al
 mov al,9
 mov [bp+8],ax
numberloop:
 call draw
 call numberdraw
 call readkey
 cmp ah,1
 je numberclose
 cmp ah,28
 je numberenter
 cmp ah,14
 je numberback
 test byte ptr [bx+2],64
 jz numberdecimal
 cmp word ptr [bp],2
 jae numberloop
 cmp al,48
 jb numberloop
 cmp al,57
 jbe numberhex
 and al,0xdf
 cmp al,65
 jb numberloop
 cmp al,70
 ja numberloop
 sub al,7
numberhex:
 sub al,48
 movzx ax,al
 mov cx,[bp+2]
 shl cx,4
 jmp numberadd
numberdecimal:
 sub al,48
 cmp al,9
 ja numberloop
 cmp word ptr [bp],3
 jae numberloop
 movzx ax,al
 mov cx,[bp+2]
 imul cx,cx,10
numberadd:
 add ax,cx
 mov [bp+2],ax
 inc word ptr [bp]
 jmp numberloop
numberback:
 cmp word ptr [bp],0
 je numberloop
 dec word ptr [bp]
 mov ax,[bp+2]
 call numberbase
 div cl
 movzx ax,al
 mov [bp+2],ax
 jmp numberloop
numberenter:
 cmp word ptr [bp],0
 je numberclose
 mov ax,[bp+2]
 movzx cx,byte ptr [bx+3]
 cmp ax,cx
 jbe numberset
 mov word ptr [bp],0
 mov word ptr [bp+2],0
 jmp numberloop
numberset:
 mov [bx+6],al
numberclose:
 add sp,12
 pop bp
 jmp mainloop

numberbase:
 mov cl,10
 test byte ptr [bx+2],64
 jz baseok
 mov cl,16
baseok:
 ret
numberdraw:
 pusha
 mov ax,[bp+8]
 mov cl,[bp+4]
 add cl,2
 mov ch,6
 mov si,[bx+8]
 call box
 ; "Min= 0   Max= n" centred under the title.
 movzx ax,byte ptr [bx+3]
 mov cx,16
 test byte ptr [bx+2],64
 jnz numberlimit
 dec cx
 cmp al,10
 jb numberlimit
 inc cx
 cmp al,100
 jb numberlimit
 inc cx
numberlimit:
 mov si,[bp+4]
 sub si,cx
 shr si,1
 inc si
 mov ax,si
 add al,[bp+9]
 mov ah,al
 mov al,[bp+8]
 inc al
 call at
 call strings
 add si,153
 mov cx,14
 mov ah,NORMAL
 call puts
 mov al,[bx+3]
 test byte ptr [bx+2],64
 jz limitdec
 call puthex
 jmp limitdone
limitdec:
 call putdec
limitdone:
 ; Prompt, then the digits typed so far in a 6-character field.
 mov ax,[bp+8]
 add al,3
 add ah,3
 call at
 call strings
 add si,131
 mov cx,22
 mov ah,NORMAL
 call puts
 test byte ptr [bx+2],64
 jz promptdone
 mov byte ptr es:[di-26],72
 mov byte ptr es:[di-22],88
promptdone:
 mov cx,[bp]
 mov ax,[bp+2]
 push di
 add di,cx
 add di,cx
 jcxz numberdigits
numberdigit:
 sub di,2
 push cx
 call numberbase
 div cl
 mov cl,al
 mov al,ah
 call hexdigit
 mov ah,SELECTED
 mov es:[di],ax
 movzx ax,cl
 pop cx
 loop numberdigit
numberdigits:
 pop di
 add di,[bp]
 add di,[bp]
 mov cx,6
 sub cx,[bp]
 mov ah,SELECTED
 mov al,32
 rep stosw
 call strings
 add si,167
 mov cx,23
 mov ax,[bp+8]
 add al,4
 call centered
 popa
 ret

; Centre CX characters at DS:SI on row AL between column AH+1 and AH+[bp+4] (help colour).
centered:
 pusha
 mov dx,[bp+4]
 sub dx,cx
 shr dx,1
 add ah,dl
 inc ah
 call at
 mov ah,HELP
 call puts
 popa
 ret

; Box at row AL, column AH, CL wide, CH high, with shadow and the label at SI as its title.
box:
 pusha
 mov dx,ax
 mov bx,cx
 call at
 xor si,si
boxrow:
 push di
 mov ah,NORMAL
 mov al,179
 mov cl,32
 mov ch,179
 test si,si
 jnz boxlast
 mov al,218
 mov cl,196
 mov ch,191
boxlast:
 push ax
 movzx ax,bh
 dec ax
 cmp si,ax
 pop ax
 jne boxcells
 mov al,192
 mov cl,196
 mov ch,217
boxcells:
 stosw
 mov al,cl
 push cx
 movzx cx,bl
 sub cx,2
 rep stosw
 pop cx
 mov al,ch
 stosw
 test si,si
 jz boxnoshadow
 mov byte ptr es:[di+1],8
 mov byte ptr es:[di+3],8
boxnoshadow:
 pop di
 add di,160
 inc si
 movzx ax,bh
 cmp si,ax
 jb boxrow
 cmp di,4000
 jae boxtitle
 add di,4
 movzx cx,bl
boxshadow:
 mov byte ptr es:[di+1],8
 add di,2
 loop boxshadow
boxtitle:
 mov bp,sp
 mov si,[bp+2]
 mov cx,41
 call trim
 movzx ax,bl
 sub ax,4
 sub ax,cx
 sar ax,1
 add al,dh
 inc al
 mov ah,al
 mov al,dl
 call at
 mov ah,MENU
 mov al,32
 stosw
 call puts
 mov al,32
 stosw
 popa
 ret

; Repaint the page for the selection in BX.
draw:
 pusha
 mov si,dx
 sub si,4000
 xor di,di
 mov cx,80
 rep movsw
 ; Complete the bottom border and print our own hints, even on a main-menu host.
 mov di,3360
 mov ah,NORMAL
 mov al,196
 mov cx,80
 rep stosw
 mov byte ptr es:[3360],192
 mov byte ptr es:[3470],193
 mov byte ptr es:[3518],217
 call strings
 add si,190
 mov ah,HELP
 mov cx,240
 call puts
 mov di,160
 mov ah,MENU
 mov al,32
 mov cx,80
 rep stosw
 mov ah,NORMAL
 mov cx,1520
 rep stosw
 mov di,320
 mov al,218
 stosw
 mov al,196
 mov cx,78
 rep stosw
 mov al,191
 stosw
 mov byte ptr es:[430],194
 mov di,480
 mov al,179
 mov cx,18
frame:
 mov es:[di],ax
 mov es:[di+110],ax
 mov es:[di+158],ax
 add di,160
 loop frame
 mov di,750
 mov al,195
 stosw
 mov al,196
 mov cx,23
 rep stosw
 mov al,180
 stosw
 call strings
 push si
 add si,80
 mov di,606
 mov ah,HELP
 mov cx,9
 call puts
 mov di,914
 mov cx,13
 call puts
 ; Menu level: the host page's arrows plus one, plus one per subpage.
 mov si,dx
 sub si,3086
 mov cx,22
 xor bp,bp
level:
 lodsw
 cmp al,16
 jne levelnext
 inc bp
levelnext:
 loop level
 mov di,dx
 mov di,[di+4]
 mov di,[di+10]
depth:
 test di,di
 jz depthdone
 inc bp
 mov di,[di+10]
 jmp depth
depthdone:
; TABS_BEGIN
 dec bp
; TABS_END
 inc bp
 mov cx,bp
 cmp cx,9
 jbe levelshow
 mov cx,9
levelshow:
 mov di,940
 mov ah,HELP
 mov al,16
 rep stosw
 ; Title row: the page title, the tab bar, or the name of the opened subpage.
 pop si
 mov di,dx
 mov di,[di+4]
 mov di,[di+10]
 test di,di
 jz titlebar
; TABS_BEGIN
 cmp word ptr [di+10],0
 je titlebar
; TABS_END
 mov si,[di+8]
 mov cx,41
 call trim
 mov ax,80
 sub ax,cx
 shr ax,1
 shl ax,1
 add ax,160
 mov di,ax
 mov ah,MENU
 call puts
 jmp items
titlebar:
 mov di,160
 mov cx,80
 mov ah,MENU
 call puts
; TABS_BEGIN
 mov si,dx
 mov si,[si+4]
 mov si,[si+10]
 movzx di,byte ptr [si]
 shl di,1
 add di,161
 movzx cx,byte ptr [si+2]
 mov al,ACTIVETAB
activetab:
 mov es:[di],al
 add di,2
 loop activetab
; TABS_END
items:
 mov si,dx
 mov si,[si+4]
 mov di,486
 mov cx,18
 xor bp,bp
itemrow:
 call hiddenrow
 jc itemnext
 test bp,bp
 jz itemdraw
 test byte ptr [si+7],32
 jz itemdraw
 add di,160
 dec cx
 jz moredown
itemdraw:
 mov bp,1
 call drawrow
 add di,160
 dec cx
 jz itemfull
itemnext:
 test byte ptr [si+7],2
 jnz moreup
 add si,16
 jmp itemrow
itemfull:
 ; the page is full: the down arrow only when a shown row follows
 test byte ptr [si+7],2
 jnz moreup
 add si,16
 call hiddenrow
 jc itemfull
moredown:
 mov ah,HIGHLIGHT
 mov al,25
 mov es:[3306],ax
moreup:
 mov si,dx
 mov si,[si+4]
moreupscan:
 test byte ptr [si+7],1
 jnz help
 sub si,16
 call hiddenrow
 jc moreupscan
 mov ah,HIGHLIGHT
 mov al,24
 mov es:[586],ax
help:
 test byte ptr [bx+7],16
 jz drawn
 mov si,[bx+8]
 add si,41
 test byte ptr [bx+7],128
 jz helplengths
 add si,8
 test byte ptr [si-1],128
 jz helplengths
 add si,2
helplengths:
 mov dx,si
 mov si,[bx+8]
 sub si,2
 sub si,[si]
 mov di,1234
 mov ah,HELP
helpline:
 cmp di,3360
 jae drawn
 push bx
 mov bx,dx
 movzx cx,byte ptr [bx]
 pop bx
 jcxz drawn
 inc dx
 push di
helpchar:
 lodsb
 cmp al,10
 je helpskip
 cmp al,32
 jb helpsubstitute
 cmp al,126
 jbe helpprintable
helpsubstitute:
 mov al,63
helpprintable:
 stosw
helpskip:
 loop helpchar
 pop di
 add di,160
 jmp helpline
drawn:
 popa
 ret

; One setting at row DI (column 3). BX is the selection.
drawrow:
 pusha
 mov ah,NORMAL
 cmp byte ptr [si+1],0
 jne rowlabel
 test byte ptr [si+7],4
 jnz rowlabel
 mov al,16
 mov es:[di-4],ax
rowlabel:
 push di
 mov cx,27
 test byte ptr [si+7],4
 jz rowgrey
 mov ah,SHOWONLY
 cmp si,bx
 jne rowsub
 mov ah,SELECTED
 jmp rowsub
rowgrey:
 call locked
 jnc rowsub
 mov ah,SHOWONLY
rowsub:
 test byte ptr [si+7],64
 jz rowtext
 mov al,196
 stosw
 mov al,32
 stosw
 sub cx,2
rowtext:
 push si
 mov si,[si+8]
 call puts
 pop si
 pop di
 add di,54
 test byte ptr [si+7],128
 jz rowvalue
 call reading
rowvalue:
 add di,2
 test byte ptr [si+7],4
 jnz rowdone
 mov ah,VALUECOLOR
 call locked
 jnc rowselected
 mov ah,SHOWONLY
rowselected:
 cmp si,bx
 jne rowcolor
 mov ah,SELECTED
rowcolor:
 cmp byte ptr [si+1],0
 jne rowfield
 mov si,[si+4]
 mov cx,22
 call trim
 call puts
 jmp rowdone
rowfield:
 mov al,91
 stosw
 test byte ptr [si+7],8
 jz rowlist
 mov al,[si+6]
 test byte ptr [si+2],64
 jz rowdecimal
 call puthex
 jmp rowclose
rowdecimal:
 call putdec
 jmp rowclose
rowlist:
 movzx cx,byte ptr [si+6]
 cmp cl,[si+3]
 jbe rowoption
 movzx cx,byte ptr [si+3]
 inc cx
rowoption:
 imul cx,cx,30
 mov si,[si+4]
 add si,cx
 mov cx,22
 call trim
 test cx,cx
 jnz rowtrimmed
 inc cx
rowtrimmed:
 call puts
rowclose:
 mov al,93
 stosw
rowdone:
 popa
 cmp si,bx
 je bar
 ret

; The selected row at DI (column 3) gets the highlight bar (SelectionBar.inc: columns 1-51 in the selection colour) when
; the host page has one: its own selected line, the one that opened this page, shows it. Only a bar reaches column 1 or, in
; the right half of the classic main menu, column 78.
bar:
 pusha
 mov si,dx
 sub si,3517
 mov al,SELECTED
 mov cx,19
barhost:
 cmp [si],al
 je barfound
 cmp [si+154],al
 je barfound
 add si,160
 loop barhost
 popa
 ret
barfound:
 mov cx,51
barcell:
 mov es:[di-3],al
 add di,2
 loop barcell
 popa
 ret

; Register reading of descriptor SI, right-aligned in parentheses ending at column DI.
reading:
 .byte 0x66,0x60
 mov bp,[si+4]
 mov si,[si+8]
 add si,41
 mov eax,[si]
 cmp word ptr [si+2],0x5253
 je readingslot
 call pciread
readingvalue:
 mov cl,[si+6]
 shr eax,cl
 and ax,[si+4]
 movzx cx,byte ptr [si+7]
 mov bh,NORMAL
 mov bl,32
 mov es:[di],bx
 mov bl,41
 mov es:[di-2],bx
 sub di,4
 cmp cx,1
 jne readingmap
 inc ax
 mov cx,10
 mov bl,84
 mov es:[di],bx
 sub di,2
 jmp readingdigits
readingmap:
 test cl,128
 jz readingraw
 mov si,[si+8]
 mov ch,[si]
 inc si
readingfind:
 cmp ax,[si]
 je readingfound
 add si,4
 dec ch
 jnz readingfind
readingraw:
 test cl,32
 mov cx,10
 jz readingdigits
 mov cx,16
 jmp readingdigits
readingfound:
 movzx cx,byte ptr [si+3]
 movzx si,byte ptr [si+2]
 imul si,si,30
 add si,bp
 add si,cx
readingtext:
 dec si
 mov bl,[si]
 mov es:[di],bx
 sub di,2
 loop readingtext
 jmp readingopen
readingdigits:
 xor dx,dx
 div cx
 add dl,48
 cmp dl,57
 jbe readingnumeral
 add dl,7
readingnumeral:
 mov dh,bh
 mov es:[di],dx
 sub di,2
 test ax,ax
 jnz readingdigits
readingopen:
 mov bl,40
 mov es:[di],bx
 mov bl,32
 mov es:[di-2],bx
 .byte 0x66,0x61
 ret

; EAX = the PCI configuration register at address EAX. Restores the address port, changes CX and DX.
pciread:
 mov ecx,eax
 pushf
 cli
 mov dx,0xcf8
 in eax,dx
 push eax
 mov eax,ecx
 out dx,eax
 mov dl,0xfc
 in eax,dx
 mov ecx,eax
 pop eax
 mov dl,0xf8
 out dx,eax
 popf
 mov eax,ecx
 ret

; A field no register reports (address 5253xxxxh: low byte = table offset of any byte, 100h = in every multiplier row): EAX = its
; dword in the ROMSIP table the chipset loaded at reset. Host bridge F0h names it: bit 0 user/safe, bit 3 FSB strap
; (they pick the pointer at FFE0h/E4h/E8h/ECh of the top bank) and bits 28-31 the multiplier row.
readingslot:
 push es
 push di
 sub sp,16
 mov di,sp
 push ss
 pop es
 mov bx,ax
 mov eax,0x800000f0
 call pciread
 test bh,1
 mov bh,0
 jz slottable
 mov ecx,eax
 shr ecx,25
 and cl,0x78
 add bl,cl
slottable:
 mov cx,ax
 and ax,1
 shl ax,2
 and cx,8
 add ax,cx
 xchg ax,bx
 push ax
 mov ax,0xffe0
 call flashread
 mov cx,es:[bx+di]
 pop bx
 mov ax,bx
 and ax,0xf0
 and cx,0xfff0
 add ax,cx
 call flashread
 and bx,15
 mov eax,es:[bx+di]
 add sp,16
 pop di
 pop es
 jmp readingvalue

; Copies the 16 flash bytes at top bank offset AX to ES:DI, with the BIOS's own read routine through its F000 call gate.
; That routine enters protected mode for a moment, so interrupts stay off.
flashread:
 pushf
 cli
 .byte 0x66,0x60
 push ds
 push es
 .byte 0x0f,0xa0
 .byte 0x0f,0xa8
 movzx esi,ax
 or esi,0xffff0007
 movzx edi,di
 mov ecx,16
 push cs
 .byte 0xe8,11,0  ; call flashgate, 16-bit (the assembler's own call pushes 32 bits, and the gate returns far)
 .byte 0x0f,0xa9
 .byte 0x0f,0xa1
 pop es
 pop ds
 .byte 0x66,0x61
 popf
 ret
flashgate:
 .byte 0x68
 .word FLASHREAD
 .byte 0xea,0,0x80,0,0xe0

; CF set when the setting at SI is greyed: its parent (descriptor +12, a setting) disables it, by kind +14
; (0 editable only when equal, 1 greyed when equal, 2 greyed below, 3 greyed above) and value +15, or the
; parent is itself greyed (up to 8 levels). The value stays as it is; the boot code skips its registers.
isgrey:
 push ax
 push cx
 push si
 push di
 mov cx,8
greylevel:
 cmp byte ptr [si+1],0
 je greyno
 mov di,[si+12]
 test di,di
 jz greyno
 mov al,[di+6]
 mov ah,[si+14]
 cmp ah,1
 jb greyunlessequal
 je greyifequal
 cmp ah,2
 je greyifbelow
 cmp al,[si+15]
 ja greyyes
 jmp greyup
greyunlessequal:
 cmp al,[si+15]
 jne greyyes
 jmp greyup
greyifequal:
 cmp al,[si+15]
 je greyyes
 jmp greyup
greyifbelow:
 cmp al,[si+15]
 jb greyyes
greyup:
 mov si,di
 loop greylevel
greyno:
 clc
 jmp greydone
greyyes:
 stc
greydone:
 pop di
 pop si
 pop cx
 pop ax
 ret

; BX one row up/down on its page, wrapping at the ends.
stepup:
 test byte ptr [bx+7],1
 jz stepupone
stepuplast:
 test byte ptr [bx+7],2
 jnz stepped
 add bx,16
 jmp stepuplast
stepupone:
 sub bx,16
stepped:
 ret
stepdown:
 test byte ptr [bx+7],2
 jz stepdownone
stepdownfirst:
 test byte ptr [bx+7],1
 jnz stepped
 sub bx,16
 jmp stepdownfirst
stepdownone:
 add bx,16
 ret

; CF set when the row at BX cannot hold the cursor: greyed by its parent, show-only, hidden, or a label line.
greybx:
 push si
 mov si,bx
 test byte ptr [si+7],4
 jnz greybxno
 call hiddenrow
 jc greybxdone
 call locked
 jmp greybxdone
greybxno:
 stc
greybxdone:
 pop si
 ret

; CF set when the setting at SI cannot be changed: greyed by its parent, or show-only (+2 bit 08h).
locked:
 cmp byte ptr [si+1],0
 je lockedgrey
 test byte ptr [si+2],8
 jz lockedgrey
 stc
 ret
lockedgrey:
 jmp isgrey

; CF set when the row at SI is hidden (+2 bit 10h on a setting or a label line): not drawn, keeps its value.
hiddenrow:
 cmp byte ptr [si+1],0
 jne hiddenbit
 test byte ptr [si+7],4
 jz hiddenno
hiddenbit:
 test byte ptr [si+2],0x10
 jz hiddenno
 stc
 ret
hiddenno:
 clc
 ret

; Visible options (+2 bit 20h): after the option texts, a count byte and that many option values.
; SI = the count byte.
optlist:
 push ax
 movzx si,byte ptr [bx+3]
 add si,2
 imul si,si,30
 add si,[bx+4]
 pop ax
 ret
; CX = choices in the option box.
optcount:
 test byte ptr [bx+2],0x20
 jnz optcountlist
 movzx cx,byte ptr [bx+3]
 inc cx
 ret
optcountlist:
 push si
 call optlist
 movzx cx,byte ptr [si]
 pop si
 ret
; AX = choice position, AL = its option value.
optval:
 test byte ptr [bx+2],0x20
 jz optvaldone
 push si
 call optlist
 add si,ax
 mov al,[si+1]
 pop si
optvaldone:
 ret
; AL = option value, AX = its position, or 0FFFFh when it is not a choice.
optpos:
 test byte ptr [bx+2],0x20
 jnz optposlist
 cmp al,[bx+3]
 ja optposnone
 movzx ax,al
 ret
optposnone:
 mov ax,0xffff
 ret
optposlist:
 push cx
 push si
 push di
 call optlist
 movzx cx,byte ptr [si]
 inc si
 xor di,di
optposscan:
 cmp di,cx
 jae optposmiss
 cmp al,[si]
 je optposhit
 inc si
 inc di
 jmp optposscan
optposhit:
 mov ax,di
 jmp optposend
optposmiss:
 mov ax,0xffff
optposend:
 pop di
 pop si
 pop cx
 ret

; The selection never rests on a greyed setting (a page opened, F5, a tab change): move down to the next one.
settle:
 call greybx
 jnc settled
 push cx
 push si
 mov si,bx
 mov cx,64
settlenext:
 call stepdown
 call greybx
 jnc settlemoved
 cmp bx,si
 je settlemoved
 loop settlenext
settlemoved:
 pop si
 pop cx
 call ensure
settled:
 ret

; Keep the selection in BX on screen: 18 rows, a blank line above a setting except at the top.
ensure:
 push si
 push cx
 push di
 mov si,dx
 cmp bx,[si+4]
 jae ensurefit
 mov [si+4],bx
 jmp ensured
ensurefit:
 mov di,[si+4]
ensurecount:
 mov cx,1
 push di
ensurerow:
 cmp di,bx
 je ensuretotal
 add di,16
 push si
 mov si,di
 call hiddenrow
 pop si
 jc ensurerow
 inc cx
 test byte ptr [di+7],32
 jz ensurerow
 inc cx
 jmp ensurerow
ensuretotal:
 pop di
 cmp cx,18
 jbe ensurekeep
 add di,16
 jmp ensurecount
ensurekeep:
 mov [si+4],di
ensured:
 pop di
 pop cx
 pop si
 ret

; Load every setting from the CMOS buffer (also F5, previous values).
loadvals:
 pusha
 mov bx,dx
 mov cx,[bx]
 add bx,6
loadone:
 cmp byte ptr [bx+1],0
 je loadnext
 movzx si,byte ptr [bx]
 mov al,[bp+si]
 and al,[bx+1]
 push cx
 mov cl,[bx+2]
 and cl,7
 shr al,cl
 pop cx
 mov [bx+6],al
loadnext:
 add bx,16
 loop loadone
 popa
 ret

; DS:SI string, ES:DI screen, CX characters, AH colour.
puts:
 jcxz putsdone
putschar:
 lodsb
 stosw
 loop putschar
putsdone:
 ret

; CX = length of the CX-character field at SI without trailing spaces.
trim:
 push bx
 mov bx,si
 add bx,cx
trimback:
 cmp bx,si
 je trimmed
 cmp byte ptr [bx-1],32
 jne trimmed
 dec bx
 jmp trimback
trimmed:
 mov cx,bx
 sub cx,si
 pop bx
 ret

; AL decimal at ES:DI in colour AH.
puthex:
 push ax
 shr al,4
 call hexdigit
 stosw
 pop ax
 and al,15
 call hexdigit
 stosw
 ret
hexdigit:
 add al,48
 cmp al,57
 jbe hexok
 add al,7
hexok:
 ret

putdec:
 push bx
 push cx
 push dx
 mov bh,ah
 xor cx,cx
 xor ah,ah
 mov bl,10
putdecsplit:
 div bl
 mov dl,ah
 push dx
 inc cx
 xor ah,ah
 test al,al
 jnz putdecsplit
putdecshow:
 pop ax
 add al,48
 mov ah,bh
 stosw
 loop putdecshow
 pop dx
 pop cx
 pop bx
 ret

; DI = screen offset of row AL, column AH.
at:
 push ax
 push cx
 movzx di,al
 imul di,di,160
 movzx cx,ah
 shl cx,1
 add di,cx
 pop cx
 pop ax
 ret

; SI = the fixed strings after the descriptors.
strings:
 mov si,dx
 imul si,word ptr [si],16
 add si,dx
 add si,6
 ret

readkey:
 pusha
 xor ah,ah
 .byte 0x0f,0xa0
 int 22
 .byte 0x0f,0xa1
 mov si,sp
 mov ss:[si+14],ax
 popa
 ret

; Write the values back to the CMOS buffer, then restore the host page.
redraw:
 ; Saved PUSHF in our own callback: top + FS + far IP:CS + PUSHA + ES + DS.
 mov si,sp
 or word ptr ss:[si+28],1
leave:
 mov bx,dx
 mov cx,[bx]
 add bx,6
merge:
 cmp byte ptr [bx+1],0
 je merged
 movzx si,byte ptr [bx]
 mov al,[bx+6]
 push cx
 mov cl,[bx+2]
 and cl,7
 shl al,cl
 pop cx
 mov ah,[bx+1]
 not ah
 and ah,[bp+si]
 or al,ah
 mov [bp+si],al
merged:
 add bx,16
 loop merge
 mov bx,dx
 mov cx,[bx]
 pop word ptr [bx+4]
 add bx,6
clear:
 mov byte ptr [bx+6],0
 ; +14 holds the return position of a page link; on a setting it is the parent rule, kept
 cmp byte ptr [bx+1],0
 jne cleared
 mov word ptr [bx+14],0
cleared:
 add bx,16
 loop clear
 .byte 0x0f,0xa1
 ; Blank the screen, then swap: the host page returns and the save area is zero again.
 xor di,di
 xor ax,ax
 mov cx,2000
 rep stosw
 mov si,dx
 sub si,4000
 xor di,di
 mov cx,2000
restore:
 lodsw
 xchg es:[di],ax
 mov [si-2],ax
 scasw
 loop restore
 .byte 0xcb

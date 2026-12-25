; Keystone x86 16-bit. Each entry saves SI and jumps here with DS-independent
; CS:SI pointing to PCI address, mask, shift, format, inline flag, map pointer.
pushf
.byte 0x66,0x60
push ds
push es
push cs
pop ds
push ss
pop es
cld
pushf
cli
mov dx,0xcf8
in eax,dx
push eax
mov eax,[si]
out dx,eax
mov dl,0xfc
in eax,dx
mov ecx,eax
pop eax
mov dl,0xf8
out dx,eax
popf
mov eax,ecx
mov cl,[si+6]
shr eax,cl
and ax,[si+4]
mov bx,[si+7]
sub sp,24
mov di,sp
add di,23
mov byte ptr es:[di],0
test bh,bh
jz lookup
dec di
mov byte ptr es:[di],41
lookup:
test bl,128
jz numeric
mov si,[si+9]
xor cx,cx
mov cl,[si]
inc si
scan:
mov dl,[si+2]
cmp ax,[si]
lea si,[si+3]
je found
xor dh,dh
add si,dx
loop scan
jmp numeric
found:
mov cl,dl
sub di,cx
push di
rep movsb
pop di
jmp finish
numeric:
cmp bl,1
jne base
inc ax
dec di
mov byte ptr es:[di],84
base:
mov cx,10
test bl,32
jz digit
mov cl,16
digit:
xor dx,dx
div cx
add dl,48
cmp dl,57
jbe emit
add dl,7
emit:
dec di
mov es:[di],dl
test ax,ax
jnz digit
finish:
mov si,di
push ss
pop ds
test bh,bh
jz print
dec si
mov byte ptr [si],40
mov ax,sp
add ax,25
sub ax,si
push word ptr [bp+0x101]
sub [bp+0x101],al
print:
push bx
.byte 0x9a,0x34,0x12,0,0xf0
pop bx
test bh,bh
jz done
pop word ptr [bp+0x101]
done:
add sp,24
pop es
pop ds
.byte 0x66,0x61
popf
pop si
.byte 0xcb

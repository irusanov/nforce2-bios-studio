bits 16
db 0x55,0xAA,1
jmp short start
times 3 db 0
start:
  pusha
  ; hook INT 60h to a local handler
  xor ax,ax
  mov es,ax
  mov word [es:0x180], handler
  mov [es:0x182], cs
  mov ax, 0x1234
  int 0x60            ; handler adds 1 to ax and sets carry via iret flags
  jnc fail
  cmp ax, 0x1235
  jne fail
  ; far call + retf
  call 0xC000:farsub
  cmp bx, 0x77
  jne fail
  ; les / rep stosw / lds
  push cs
  pop ds
  les di, [ptr]
  mov cx, 4
  mov ax, 0xBEEF
  cld
  rep stosw
  cmp word [es:0x0100], 0xBEEF
  jne fail
  cmp word [es:0x0106], 0xBEEF
  jne fail
  ; enter/leave
  enter 8,0
  leave
  ; in/out to unused port, int 10h teletype
  mov ah,0x0e
  mov al,'O'
  int 0x10
  mov al,'K'
  int 0x10
  popa
  retf
fail:
  mov ah,0x0e
  mov al,'F'
  int 0x10
  popa
  retf
handler:
  inc ax
  push bp
  mov bp,sp
  or word [bp+6], 1
  pop bp
  iret
farsub:
  mov bx,0x77
  retf
ptr: dw 0x0100, 0x2000
times 512-($-$$)-1 db 0
db 0

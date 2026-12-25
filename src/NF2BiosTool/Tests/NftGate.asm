; Sub-item gate routine of the $NFT option ROM (NftRom.GateRoutineBytes). nasm -f bin NftGate.asm
; 1234h = gate entries offset, 5678h = entry count (patched by NftRom.Build); the first call goes to the upper
; CMOS routine instead of rd when the ROM has one. Entry: dw key (offset of the field's first action), db parent index,
; db kind (LinkKind), dw parent mask, dw value.
bits 16
org 0

gate:
  call rd
  push bx
  push cx
  push dx
  push di
  push si
  push ax
  mov di, si
  mov si, 0x1234
  mov cx, 0x5678
gloop:
  jcxz gpass
  cmp word [si], di
  jne gnext
  mov al, byte [si+2]
  mov bl, al
  inc al
  call rd
  mov dh, al
  mov al, bl
%ifdef UPPER_PARENT
  call parent_read
%else
  call rd
%endif
  mov dl, al
  mov ax, word [si+4]
  and dx, ax
gshift:
  test al, 1
  jnz gshifted
  shr ax, 1
  shr dx, 1
  jmp gshift
gshifted:
  cmp dx, word [si+6]
  lahf
  mov al, byte [si+3]
  test al, al
  jnz gk1
  sahf
  jne gfail
  jmp gnext
gk1:
  cmp al, 1
  jne gk2
  sahf
  je gfail
  jmp gnext
gk2:
  cmp al, 2
  jne gk3
  sahf
  jb gfail
  jmp gnext
gk3:
  sahf
  ja gfail
gnext:
  add si, 8
  dec cx
  jmp gloop
gfail:
  pop ax
  xor al, al
  jmp gout
gpass:
  pop ax
gout:
  pop si
  pop di
  pop dx
  pop cx
  pop bx
  ret
rd:
  cmp al, 0x80
  jae rdup
  out 0x70, al
  in al, 0x71
  ret
rdup:
  out 0x72, al
  in al, 0x73
  ret

; NftRom.ParentRead appends this only for upper-bank parents.
; UPPER_PARENT is the address of UpperReadRoutine, which sets carry on failure.
%ifdef UPPER_PARENT
parent_read:
  cmp al, 0x80
  jb rd
  call UPPER_PARENT
  jnc parent_ok
  pop ax                 ; discard the return address before gfail
  jmp gfail
parent_ok:
  ret
%endif

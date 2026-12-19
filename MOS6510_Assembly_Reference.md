# MOS 6510 Assembly Language Reference

The **MOS 6510** is the CPU of the Commodore 64. It runs the full **6502 instruction set** and adds a built-in 6-bit I/O port at addresses `$0000`/`$0001`, which the C64 uses for memory banking and the datasette. Every instruction, addressing mode, opcode and timing in this document applies to the 6502 as well.

---

## Table of Contents

1. [Registers](#1-registers)
2. [Status Flags](#2-status-register-p--flags)
3. [Memory Map Essentials](#3-memory-map-essentials)
4. [6510 I/O Port ($00/$01)](#4-the-6510-io-port-0000--0001)
5. [Assembler Syntax](#5-assembler-syntax-conventions)
6. [Addressing Modes](#6-addressing-modes)
7. [Instruction Set Overview](#7-instruction-set-overview-by-group)
8. [Instruction Reference (A–Z)](#8-instruction-reference-az)
9. [Hardware Quirks](#9-hardware-quirks--gotchas)
10. [Common Code Patterns](#10-common-code-patterns)
11. [Appendix: Undocumented Opcodes](#11-appendix-undocumented-illegal-opcodes)

---

## 1. Registers

| Register | Size   | Name            | Purpose |
|----------|--------|-----------------|---------|
| `A`      | 8-bit  | Accumulator     | Arithmetic and logic results; the main working register |
| `X`      | 8-bit  | Index X         | Indexing, counters; the only register that can read or write `S` |
| `Y`      | 8-bit  | Index Y         | Indexing, counters; used by `(zp),Y` |
| `S`/`SP` | 8-bit  | Stack Pointer   | Offset into page 1; the stack lives at `$0100–$01FF` and grows downward |
| `P`      | 8-bit  | Processor Status| Flags (see below) |
| `PC`     | 16-bit | Program Counter | Address of the next instruction |

All registers are 8-bit except `PC`. A 16-bit value has to be handled one byte at a time, with the **little-endian** convention: low byte first, high byte second.

---

## 2. Status Register (P) – Flags

```
 Bit:  7   6   5   4   3   2   1   0
       N   V   -   B   D   I   Z   C
```

| Bit | Flag | Name      | Set when… |
|-----|------|-----------|-----------|
| 7   | `N`  | Negative  | Bit 7 of the result is 1 |
| 6   | `V`  | Overflow  | Signed overflow in `ADC`/`SBC`; bit 6 of the operand in `BIT` |
| 5   | `-`  | (unused)  | Always reads as 1 when pushed |
| 4   | `B`  | Break     | Not a real flag: it is 1 in the copy of `P` pushed by `BRK`/`PHP` and 0 in the copy pushed by IRQ/NMI |
| 3   | `D`  | Decimal   | BCD mode for `ADC`/`SBC` (set by `SED`, cleared by `CLD`) |
| 2   | `I`  | IRQ Disable | IRQs are masked (NMI is not) |
| 1   | `Z`  | Zero      | The result is 0 |
| 0   | `C`  | Carry     | Unsigned carry out, or "no borrow" in subtraction and compares |

**Flag legend** used in the instruction tables:
`*` = affected, `-` = not affected, `0` = cleared, `1` = set, `M6`/`M7` = copied from memory bit 6/7.

---

## 3. Memory Map Essentials

| Range         | Use |
|---------------|-----|
| `$0000–$0001` | 6510 I/O port (DDR and data) |
| `$0002–$00FF` | **Zero page**: fast and compact addressing, pointers |
| `$0100–$01FF` | **Hardware stack** |
| `$0200–$FFFF` | General memory (on the C64 split into RAM, ROM and I/O by banking) |
| `$FFFA–$FFFB` | **NMI** vector |
| `$FFFC–$FFFD` | **RESET** vector |
| `$FFFE–$FFFF` | **IRQ/BRK** vector |

On the C64 the KERNAL ROM forwards the vectors to RAM: IRQ → `$0314/$0315`, BRK → `$0316/$0317`, NMI → `$0318/$0319`.

---

## 4. The 6510 I/O Port ($0000 / $0001)

This port is the only hardware difference from the 6502.

| Address | Name | Function |
|---------|------|----------|
| `$0000` | DDR  | Data Direction Register: a bit set to 1 makes that pin an output (C64 default `$2F`) |
| `$0001` | PORT | Data register (C64 default `$37`) |

Bits of `$0001` on the C64:

| Bit | Name    | Meaning |
|-----|---------|---------|
| 0   | LORAM   | 1 = BASIC ROM visible at `$A000–$BFFF` |
| 1   | HIRAM   | 1 = KERNAL ROM visible at `$E000–$FFFF` |
| 2   | CHAREN  | 1 = I/O at `$D000–$DFFF`, 0 = Character ROM |
| 3   | —       | Cassette data output |
| 4   | —       | Cassette switch sense (input, 0 = button pressed) |
| 5   | —       | Cassette motor control (0 = motor on) |
| 6–7 | —       | Not connected |

Common values for bits 0–2:

| `$01` | `$A000` | `$D000` | `$E000` | Notes |
|-------|---------|---------|---------|-------|
| `$37` | BASIC   | I/O     | KERNAL  | Power-on default |
| `$36` | RAM     | I/O     | KERNAL  | BASIC banked out (most common for games) |
| `$35` | RAM     | I/O     | RAM     | KERNAL banked out too; you must supply your own IRQ vectors at `$FFFE` |
| `$34` | RAM     | RAM     | RAM     | All RAM (keep IRQs disabled) |
| `$33` | BASIC   | CHAR ROM| KERNAL  | Read the character ROM |

```asm
        SEI             ; no interrupts while banking
        LDA #$35        ; RAM at $A000 and $E000, I/O stays visible
        STA $01
```

---

## 5. Assembler Syntax Conventions

| Notation    | Meaning |
|-------------|---------|
| `$C000`     | Hexadecimal number |
| `%10101010` | Binary number |
| `42`        | Decimal number |
| `#`         | Immediate value (a literal, not an address) |
| `<label`    | Low byte of an address |
| `>label`    | High byte of an address |
| `* = $C000` | Set the origin (ACME/64tass; ca65 uses `.org`) |
| `;`         | Comment |
| `label:`    | Label (the colon is optional in many assemblers) |

---

## 6. Addressing Modes

There are 13 addressing modes. **Bytes** is the total instruction length including the opcode.

| # | Mode | Syntax | Bytes | Effective address |
|---|------|--------|-------|-------------------|
| 1 | Implied            | `CLC`          | 1 | None; the operand is part of the instruction |
| 2 | Accumulator        | `ASL A`        | 1 | Operates on A |
| 3 | Immediate          | `LDA #$10`     | 2 | The operand byte itself |
| 4 | Zero Page          | `LDA $10`      | 2 | `$00nn` |
| 5 | Zero Page,X        | `LDA $10,X`    | 2 | `($nn + X) & $FF` (wraps inside zero page) |
| 6 | Zero Page,Y        | `LDX $10,Y`    | 2 | `($nn + Y) & $FF` (only `LDX` and `STX`) |
| 7 | Absolute           | `LDA $1234`    | 3 | `$nnnn` |
| 8 | Absolute,X         | `LDA $1234,X`  | 3 | `$nnnn + X` |
| 9 | Absolute,Y         | `LDA $1234,Y`  | 3 | `$nnnn + Y` |
| 10| Indirect           | `JMP ($1234)`  | 3 | The 16-bit pointer stored at `$nnnn` (only `JMP`) |
| 11| Indexed Indirect   | `LDA ($10,X)`  | 2 | The pointer at zero page `($nn + X) & $FF` |
| 12| Indirect Indexed   | `LDA ($10),Y`  | 2 | (The pointer at zero page `$nn`) + Y |
| 13| Relative           | `BNE label`    | 2 | `PC + 2 + signed offset` (−128…+127), branches only |

### 6.1 Implied
The instruction needs no operand.
```asm
        INX             ; X = X + 1
        CLC             ; clear carry
        RTS
```

### 6.2 Accumulator
Shifts and rotates that act on A. Some assemblers accept `ASL` without the `A`.
```asm
        ASL A           ; A = A << 1
        ROR A
```

### 6.3 Immediate `#`
The value comes from the instruction itself.
```asm
        LDA #$FF        ; A = 255
        LDX #<buffer    ; X = low byte of buffer's address
        CMP #'A'        ; compare A with a character code
```

### 6.4 Zero Page
An 8-bit address in page 0 (`$00–$FF`). It is one byte shorter and usually one cycle faster than absolute.
```asm
        LDA $FB         ; A = mem[$00FB]
        STA $02
```

### 6.5 Zero Page,X / Zero Page,Y
The address is the zero-page base plus the index, and it **wraps** within page 0: `$F0,X` with `X=$20` gives `$10`, not `$110`.
```asm
        LDA $80,X       ; A = mem[($80+X) & $FF]
        LDX $10,Y       ; only LDX/STX have zp,Y
```

### 6.6 Absolute
A full 16-bit address.
```asm
        LDA $D020       ; read the border colour
        STA $0400       ; write to the first screen location
        JMP start
```

### 6.7 Absolute,X / Absolute,Y
A 16-bit base plus the index. Reads take **one extra cycle when a page boundary is crossed**.
```asm
        LDA table,X     ; A = table[X]
        STA $0400,Y     ; screen[Y] = A
```

### 6.8 Indirect (JMP only)
Jumps to the address stored at the pointer.
```asm
        JMP ($0314)     ; jump through the IRQ vector
```
> ⚠️ **Bug:** if the pointer sits at `$xxFF`, the high byte is read from `$xx00` instead of `$(xx+1)00`. See [Quirks](#9-hardware-quirks--gotchas).

### 6.9 Indexed Indirect `(zp,X)`
X is added to the zero-page address first, with wrapping, and the CPU then reads a 16-bit pointer from there. This suits a **table of pointers** kept in zero page.
```asm
        ; $10/$11 = pointer 0, $12/$13 = pointer 1 ...
        LDX #2          ; select pointer 1
        LDA ($10,X)     ; A = mem[ word at $12 ]
```

### 6.10 Indirect Indexed `(zp),Y`
The CPU reads a 16-bit pointer from zero page and then adds Y. This is the **most-used pointer mode**, for walking through buffers.
```asm
        LDA #<$0400
        STA $FB
        LDA #>$0400
        STA $FC         ; ($FB) = $0400
        LDY #0
        LDA #$20
loop:   STA ($FB),Y     ; mem[$0400 + Y] = A
        INY
        BNE loop        ; fill 256 bytes
```

### 6.11 Relative
Used only by branches. The operand is a signed 8-bit offset from the address of the **next** instruction.
```asm
loop:   DEX
        BNE loop        ; offset = $FD (-3)
```

---

## 7. Instruction Set Overview (by group)

The 6510 has 56 official instructions.

| Group | Instructions |
|-------|--------------|
| **Load / Store**    | `LDA` `LDX` `LDY` `STA` `STX` `STY` |
| **Transfer**        | `TAX` `TAY` `TXA` `TYA` `TSX` `TXS` |
| **Stack**           | `PHA` `PHP` `PLA` `PLP` |
| **Arithmetic**      | `ADC` `SBC` |
| **Compare**         | `CMP` `CPX` `CPY` |
| **Increment / Decrement** | `INC` `INX` `INY` `DEC` `DEX` `DEY` |
| **Logical**         | `AND` `ORA` `EOR` `BIT` |
| **Shift / Rotate**  | `ASL` `LSR` `ROL` `ROR` |
| **Jump / Call**     | `JMP` `JSR` `RTS` `RTI` `BRK` |
| **Branch**          | `BCC` `BCS` `BEQ` `BNE` `BMI` `BPL` `BVC` `BVS` |
| **Flag control**    | `CLC` `SEC` `CLD` `SED` `CLI` `SEI` `CLV` |
| **Misc**            | `NOP` |

---

## 8. Instruction Reference (A–Z)

**Cycles:** `+` = add 1 if a page boundary is crossed. Branches: add 1 if taken, and 1 more if the target is on a different page.

---

### ADC — Add with Carry
`A = A + M + C`

| N | V | Z | C | I | D |
|---|---|---|---|---|---|
| * | * | * | * | - | - |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate   | `ADC #$44`    | `$69` | 2 | 2  |
| Zero Page   | `ADC $44`     | `$65` | 2 | 3  |
| Zero Page,X | `ADC $44,X`   | `$75` | 2 | 4  |
| Absolute    | `ADC $4400`   | `$6D` | 3 | 4  |
| Absolute,X  | `ADC $4400,X` | `$7D` | 3 | 4+ |
| Absolute,Y  | `ADC $4400,Y` | `$79` | 3 | 4+ |
| (Ind,X)     | `ADC ($44,X)` | `$61` | 2 | 6  |
| (Ind),Y     | `ADC ($44),Y` | `$71` | 2 | 5+ |

```asm
        CLC             ; always clear carry before a fresh add
        LDA #$05
        ADC #$03        ; A = $08, C = 0
```

---

### AND — Logical AND
`A = A & M`

| N | V | Z | C |
|---|---|---|---|
| * | - | * | - |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate   | `AND #$44`    | `$29` | 2 | 2  |
| Zero Page   | `AND $44`     | `$25` | 2 | 3  |
| Zero Page,X | `AND $44,X`   | `$35` | 2 | 4  |
| Absolute    | `AND $4400`   | `$2D` | 3 | 4  |
| Absolute,X  | `AND $4400,X` | `$3D` | 3 | 4+ |
| Absolute,Y  | `AND $4400,Y` | `$39` | 3 | 4+ |
| (Ind,X)     | `AND ($44,X)` | `$21` | 2 | 6  |
| (Ind),Y     | `AND ($44),Y` | `$31` | 2 | 5+ |

```asm
        LDA $D011
        AND #%11101111  ; clear bit 4 (blank the screen)
        STA $D011
```

---

### ASL — Arithmetic Shift Left
`C ← [7..0] ← 0` (multiply by 2)

| N | V | Z | C |
|---|---|---|---|
| * | - | * | * (old bit 7) |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Accumulator | `ASL A`       | `$0A` | 1 | 2 |
| Zero Page   | `ASL $44`     | `$06` | 2 | 5 |
| Zero Page,X | `ASL $44,X`   | `$16` | 2 | 6 |
| Absolute    | `ASL $4400`   | `$0E` | 3 | 6 |
| Absolute,X  | `ASL $4400,X` | `$1E` | 3 | 7 |

```asm
        LDA #$03
        ASL A           ; A = $06
        ASL A           ; A = $0C  (x4)
```

---

### BCC — Branch if Carry Clear
Branches if `C = 0`. Flags: none affected.

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Relative | `BCC label` | `$90` | 2 | 2 (+1 taken, +1 page) |

```asm
        CMP #10
        BCC less_than_10   ; unsigned A < 10
```

---

### BCS — Branch if Carry Set
Branches if `C = 1`.

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Relative | `BCS label` | `$B0` | 2 | 2 (+1 taken, +1 page) |

```asm
        CMP #10
        BCS ge_10          ; unsigned A >= 10
```

---

### BEQ — Branch if Equal (Z = 1)

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Relative | `BEQ label` | `$F0` | 2 | 2 (+1 taken, +1 page) |

```asm
        LDA $DC01
        CMP #$EF
        BEQ space_pressed
```

---

### BIT — Bit Test
Computes `A & M` and sets only Z from it. N and V are copied from bits 7 and 6 of M. A is not changed.

| N | V | Z | C |
|---|---|---|---|
| M7 | M6 | * | - |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Zero Page | `BIT $44`   | `$24` | 2 | 3 |
| Absolute  | `BIT $4400` | `$2C` | 3 | 4 |

```asm
wait:   BIT $D011       ; N = bit 7 = raster bit 8
        BPL wait        ; wait until raster > 255
```

---

### BMI — Branch if Minus (N = 1)

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Relative | `BMI label` | `$30` | 2 | 2 (+1 taken, +1 page) |

---

### BNE — Branch if Not Equal (Z = 0)

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Relative | `BNE label` | `$D0` | 2 | 2 (+1 taken, +1 page) |

```asm
        LDX #10
loop:   DEX
        BNE loop        ; repeat 10 times
```

---

### BPL — Branch if Plus (N = 0)

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Relative | `BPL label` | `$10` | 2 | 2 (+1 taken, +1 page) |

```asm
        LDX #7
loop:   STA $D027,X     ; sprite colours 7..0
        DEX
        BPL loop        ; loop while X >= 0
```

---

### BRK — Force Interrupt
Pushes `PC+2` and then `P` (with B=1), sets I, and jumps through `$FFFE/$FFFF`.

| N | V | Z | C | I | B |
|---|---|---|---|---|---|
| - | - | - | - | 1 | 1 (pushed copy only) |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Implied | `BRK` | `$00` | 1 (+1 padding byte) | 7 |

```asm
        BRK             ; on the C64 this usually drops into a monitor
```

---

### BVC — Branch if Overflow Clear (V = 0)

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Relative | `BVC label` | `$50` | 2 | 2 (+1 taken, +1 page) |

```asm
        CLV
        BVC always      ; a relocatable "branch always"
```

---

### BVS — Branch if Overflow Set (V = 1)

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Relative | `BVS label` | `$70` | 2 | 2 (+1 taken, +1 page) |

---

### CLC — Clear Carry
`C = 0`. Implied, `$18`, 1 byte, 2 cycles.

### CLD — Clear Decimal
`D = 0`. Implied, `$D8`, 1 byte, 2 cycles.

### CLI — Clear Interrupt Disable
`I = 0` (enables IRQs). Implied, `$58`, 1 byte, 2 cycles.

### CLV — Clear Overflow
`V = 0`. Implied, `$B8`, 1 byte, 2 cycles.

```asm
        CLC
        CLD
        CLI
        CLV
```

---

### CMP — Compare Accumulator
Computes `A - M`, sets the flags and throws the result away.
Result: `C=1` if A ≥ M (unsigned), `Z=1` if A = M, `N` = bit 7 of (A−M).

| N | V | Z | C |
|---|---|---|---|
| * | - | * | * |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate   | `CMP #$44`    | `$C9` | 2 | 2  |
| Zero Page   | `CMP $44`     | `$C5` | 2 | 3  |
| Zero Page,X | `CMP $44,X`   | `$D5` | 2 | 4  |
| Absolute    | `CMP $4400`   | `$CD` | 3 | 4  |
| Absolute,X  | `CMP $4400,X` | `$DD` | 3 | 4+ |
| Absolute,Y  | `CMP $4400,Y` | `$D9` | 3 | 4+ |
| (Ind,X)     | `CMP ($44,X)` | `$C1` | 2 | 6  |
| (Ind),Y     | `CMP ($44),Y` | `$D1` | 2 | 5+ |

```asm
        LDA $D012       ; raster line
        CMP #$80
        BNE *-5         ; wait for line $80
```

---

### CPX — Compare X Register

| N | V | Z | C |
|---|---|---|---|
| * | - | * | * |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate | `CPX #$44`  | `$E0` | 2 | 2 |
| Zero Page | `CPX $44`   | `$E4` | 2 | 3 |
| Absolute  | `CPX $4400` | `$EC` | 3 | 4 |

```asm
        INX
        CPX #40
        BNE loop        ; loop for X = 0..39
```

---

### CPY — Compare Y Register

| N | V | Z | C |
|---|---|---|---|
| * | - | * | * |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate | `CPY #$44`  | `$C0` | 2 | 2 |
| Zero Page | `CPY $44`   | `$C4` | 2 | 3 |
| Absolute  | `CPY $4400` | `$CC` | 3 | 4 |

---

### DEC — Decrement Memory
`M = M - 1`

| N | V | Z | C |
|---|---|---|---|
| * | - | * | - |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Zero Page   | `DEC $44`     | `$C6` | 2 | 5 |
| Zero Page,X | `DEC $44,X`   | `$D6` | 2 | 6 |
| Absolute    | `DEC $4400`   | `$CE` | 3 | 6 |
| Absolute,X  | `DEC $4400,X` | `$DE` | 3 | 7 |

```asm
        DEC $D020       ; cycle the border colour
        DEC lives
        BEQ game_over
```

---

### DEX — Decrement X
`X = X - 1`. Sets N and Z. Implied, `$CA`, 1 byte, 2 cycles.

### DEY — Decrement Y
`Y = Y - 1`. Sets N and Z. Implied, `$88`, 1 byte, 2 cycles.

---

### EOR — Exclusive OR
`A = A ^ M`

| N | V | Z | C |
|---|---|---|---|
| * | - | * | - |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate   | `EOR #$44`    | `$49` | 2 | 2  |
| Zero Page   | `EOR $44`     | `$45` | 2 | 3  |
| Zero Page,X | `EOR $44,X`   | `$55` | 2 | 4  |
| Absolute    | `EOR $4400`   | `$4D` | 3 | 4  |
| Absolute,X  | `EOR $4400,X` | `$5D` | 3 | 4+ |
| Absolute,Y  | `EOR $4400,Y` | `$59` | 3 | 4+ |
| (Ind,X)     | `EOR ($44,X)` | `$41` | 2 | 6  |
| (Ind),Y     | `EOR ($44),Y` | `$51` | 2 | 5+ |

```asm
        LDA flag
        EOR #$01        ; toggle bit 0
        STA flag

        EOR #$FF        ; invert A (one's complement)
```

---

### INC — Increment Memory
`M = M + 1`

| N | V | Z | C |
|---|---|---|---|
| * | - | * | - |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Zero Page   | `INC $44`     | `$E6` | 2 | 5 |
| Zero Page,X | `INC $44,X`   | `$F6` | 2 | 6 |
| Absolute    | `INC $4400`   | `$EE` | 3 | 6 |
| Absolute,X  | `INC $4400,X` | `$FE` | 3 | 7 |

```asm
        INC ptr         ; 16-bit increment
        BNE +
        INC ptr+1
+
```

---

### INX — Increment X
`X = X + 1`. Sets N and Z. Implied, `$E8`, 1 byte, 2 cycles.

### INY — Increment Y
`Y = Y + 1`. Sets N and Z. Implied, `$C8`, 1 byte, 2 cycles.

---

### JMP — Jump
`PC = address`. Flags: none affected.

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Absolute | `JMP $4400`   | `$4C` | 3 | 3 |
| Indirect | `JMP ($4400)` | `$6C` | 3 | 5 |

```asm
        JMP main
        JMP ($FFFC)     ; soft reset
```

---

### JSR — Jump to Subroutine
Pushes `PC+2` (the address of the last byte of the JSR), high byte first, and then jumps. Flags: none affected.

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Absolute | `JSR $FFD2` | `$20` | 3 | 6 |

```asm
        LDA #'H'
        JSR $FFD2       ; KERNAL CHROUT: print the character in A
```

---

### LDA — Load Accumulator
`A = M`

| N | V | Z | C |
|---|---|---|---|
| * | - | * | - |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate   | `LDA #$44`    | `$A9` | 2 | 2  |
| Zero Page   | `LDA $44`     | `$A5` | 2 | 3  |
| Zero Page,X | `LDA $44,X`   | `$B5` | 2 | 4  |
| Absolute    | `LDA $4400`   | `$AD` | 3 | 4  |
| Absolute,X  | `LDA $4400,X` | `$BD` | 3 | 4+ |
| Absolute,Y  | `LDA $4400,Y` | `$B9` | 3 | 4+ |
| (Ind,X)     | `LDA ($44,X)` | `$A1` | 2 | 6  |
| (Ind),Y     | `LDA ($44),Y` | `$B1` | 2 | 5+ |

```asm
        LDA #$00
        LDA $D012
        LDA message,X
        LDA ($FB),Y
```

---

### LDX — Load X Register

| N | V | Z | C |
|---|---|---|---|
| * | - | * | - |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate   | `LDX #$44`    | `$A2` | 2 | 2  |
| Zero Page   | `LDX $44`     | `$A6` | 2 | 3  |
| Zero Page,Y | `LDX $44,Y`   | `$B6` | 2 | 4  |
| Absolute    | `LDX $4400`   | `$AE` | 3 | 4  |
| Absolute,Y  | `LDX $4400,Y` | `$BE` | 3 | 4+ |

---

### LDY — Load Y Register

| N | V | Z | C |
|---|---|---|---|
| * | - | * | - |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate   | `LDY #$44`    | `$A0` | 2 | 2  |
| Zero Page   | `LDY $44`     | `$A4` | 2 | 3  |
| Zero Page,X | `LDY $44,X`   | `$B4` | 2 | 4  |
| Absolute    | `LDY $4400`   | `$AC` | 3 | 4  |
| Absolute,X  | `LDY $4400,X` | `$BC` | 3 | 4+ |

---

### LSR — Logical Shift Right
`0 → [7..0] → C` (unsigned divide by 2)

| N | V | Z | C |
|---|---|---|---|
| 0 | - | * | * (old bit 0) |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Accumulator | `LSR A`       | `$4A` | 1 | 2 |
| Zero Page   | `LSR $44`     | `$46` | 2 | 5 |
| Zero Page,X | `LSR $44,X`   | `$56` | 2 | 6 |
| Absolute    | `LSR $4400`   | `$4E` | 3 | 6 |
| Absolute,X  | `LSR $4400,X` | `$5E` | 3 | 7 |

```asm
        LDA value
        LSR A
        LSR A
        LSR A
        LSR A           ; A = high nibble
```

---

### NOP — No Operation
Does nothing. Implied, `$EA`, 1 byte, 2 cycles. Useful for timing and for patching out code.

---

### ORA — Logical Inclusive OR
`A = A | M`

| N | V | Z | C |
|---|---|---|---|
| * | - | * | - |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate   | `ORA #$44`    | `$09` | 2 | 2  |
| Zero Page   | `ORA $44`     | `$05` | 2 | 3  |
| Zero Page,X | `ORA $44,X`   | `$15` | 2 | 4  |
| Absolute    | `ORA $4400`   | `$0D` | 3 | 4  |
| Absolute,X  | `ORA $4400,X` | `$1D` | 3 | 4+ |
| Absolute,Y  | `ORA $4400,Y` | `$19` | 3 | 4+ |
| (Ind,X)     | `ORA ($44,X)` | `$01` | 2 | 6  |
| (Ind),Y     | `ORA ($44),Y` | `$11` | 2 | 5+ |

```asm
        LDA $D015
        ORA #%00000001  ; enable sprite 0
        STA $D015
```

---

### PHA — Push Accumulator
Implied, `$48`, 1 byte, 3 cycles. Flags: none affected.

### PHP — Push Processor Status
Pushes P with B and bit 5 set. Implied, `$08`, 1 byte, 3 cycles.

### PLA — Pull Accumulator
Sets N and Z. Implied, `$68`, 1 byte, 4 cycles.

### PLP — Pull Processor Status
Loads all flags from the stack (B and bit 5 are ignored). Implied, `$28`, 1 byte, 4 cycles.

```asm
        PHA             ; save A, X, Y
        TXA
        PHA
        TYA
        PHA
        ; ... work ...
        PLA             ; restore in reverse order
        TAY
        PLA
        TAX
        PLA
```

---

### ROL — Rotate Left
`C ← [7..0] ← C`

| N | V | Z | C |
|---|---|---|---|
| * | - | * | * (old bit 7) |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Accumulator | `ROL A`       | `$2A` | 1 | 2 |
| Zero Page   | `ROL $44`     | `$26` | 2 | 5 |
| Zero Page,X | `ROL $44,X`   | `$36` | 2 | 6 |
| Absolute    | `ROL $4400`   | `$2E` | 3 | 6 |
| Absolute,X  | `ROL $4400,X` | `$3E` | 3 | 7 |

```asm
        ASL lo          ; 16-bit shift left
        ROL hi          ; carry goes into the high byte
```

---

### ROR — Rotate Right
`C → [7..0] → C`

| N | V | Z | C |
|---|---|---|---|
| * | - | * | * (old bit 0) |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Accumulator | `ROR A`       | `$6A` | 1 | 2 |
| Zero Page   | `ROR $44`     | `$66` | 2 | 5 |
| Zero Page,X | `ROR $44,X`   | `$76` | 2 | 6 |
| Absolute    | `ROR $4400`   | `$6E` | 3 | 6 |
| Absolute,X  | `ROR $4400,X` | `$7E` | 3 | 7 |

```asm
        LSR hi          ; 16-bit shift right
        ROR lo
```

---

### RTI — Return from Interrupt
Pulls P, then PC (without the +1 that RTS adds). Flags: all restored from the stack.
Implied, `$40`, 1 byte, 6 cycles.

```asm
irq:    PHA
        ; ...
        ASL $D019       ; acknowledge the VIC interrupt
        PLA
        RTI
```

---

### RTS — Return from Subroutine
Pulls PC from the stack and adds 1. Flags: none affected.
Implied, `$60`, 1 byte, 6 cycles.

---

### SBC — Subtract with Carry
`A = A - M - (1 - C)`. **Set the carry before subtracting** (C=1 means "no borrow").

| N | V | Z | C |
|---|---|---|---|
| * | * | * | * |

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Immediate   | `SBC #$44`    | `$E9` | 2 | 2  |
| Zero Page   | `SBC $44`     | `$E5` | 2 | 3  |
| Zero Page,X | `SBC $44,X`   | `$F5` | 2 | 4  |
| Absolute    | `SBC $4400`   | `$ED` | 3 | 4  |
| Absolute,X  | `SBC $4400,X` | `$FD` | 3 | 4+ |
| Absolute,Y  | `SBC $4400,Y` | `$F9` | 3 | 4+ |
| (Ind,X)     | `SBC ($44,X)` | `$E1` | 2 | 6  |
| (Ind),Y     | `SBC ($44),Y` | `$F1` | 2 | 5+ |

```asm
        SEC
        LDA #$10
        SBC #$01        ; A = $0F, C = 1 (no borrow)
```

---

### SEC — Set Carry
`C = 1`. Implied, `$38`, 1 byte, 2 cycles.

### SED — Set Decimal
`D = 1`. Implied, `$F8`, 1 byte, 2 cycles.

### SEI — Set Interrupt Disable
`I = 1` (masks IRQ). Implied, `$78`, 1 byte, 2 cycles.

```asm
        SED             ; BCD score add
        CLC
        LDA score
        ADC #$25        ; $75 + $25 = $00, C=1 (BCD 100)
        STA score
        CLD
```

---

### STA — Store Accumulator
`M = A`. Flags: none affected.

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Zero Page   | `STA $44`     | `$85` | 2 | 3 |
| Zero Page,X | `STA $44,X`   | `$95` | 2 | 4 |
| Absolute    | `STA $4400`   | `$8D` | 3 | 4 |
| Absolute,X  | `STA $4400,X` | `$9D` | 3 | 5 |
| Absolute,Y  | `STA $4400,Y` | `$99` | 3 | 5 |
| (Ind,X)     | `STA ($44,X)` | `$81` | 2 | 6 |
| (Ind),Y     | `STA ($44),Y` | `$91` | 2 | 6 |

Stores always take the full cycle count; there is no page-crossing penalty or saving.

```asm
        LDA #$00
        STA $D020       ; black border
        STA $D021       ; black background
```

---

### STX — Store X Register

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Zero Page   | `STX $44`   | `$86` | 2 | 3 |
| Zero Page,Y | `STX $44,Y` | `$96` | 2 | 4 |
| Absolute    | `STX $4400` | `$8E` | 3 | 4 |

### STY — Store Y Register

| Mode | Syntax | Opcode | Bytes | Cycles |
|------|--------|--------|-------|--------|
| Zero Page   | `STY $44`   | `$84` | 2 | 3 |
| Zero Page,X | `STY $44,X` | `$94` | 2 | 4 |
| Absolute    | `STY $4400` | `$8C` | 3 | 4 |

---

### Register Transfers

All are implied, 1 byte, 2 cycles.

| Instr | Operation | Opcode | Flags |
|-------|-----------|--------|-------|
| `TAX` | X = A     | `$AA`  | N Z |
| `TAY` | Y = A     | `$A8`  | N Z |
| `TXA` | A = X     | `$8A`  | N Z |
| `TYA` | A = Y     | `$98`  | N Z |
| `TSX` | X = S     | `$BA`  | N Z |
| `TXS` | S = X     | `$9A`  | **none** |

```asm
        LDX #$FF
        TXS             ; reset the stack pointer
```

---

## 9. Hardware Quirks & Gotchas

1. **JMP indirect page bug.** `JMP ($10FF)` reads the low byte from `$10FF` and the high byte from **`$1000`**, not `$1100`. Never place a vector at `$xxFF`.
2. **Zero-page wraparound.** `zp,X`, `zp,Y` and `(zp,X)` never leave page 0. `LDA ($FF),Y` reads its pointer from `$FF` and `$00`.
3. **Decimal mode flags.** On the NMOS 6510, N, V and Z are unreliable after `ADC`/`SBC` in decimal mode; only C is valid. Interrupts do **not** clear D, so IRQ handlers that do arithmetic should run `CLD`.
4. **BRK is 2 bytes.** It pushes `PC+2`, so the byte after `BRK` is skipped on `RTI`.
5. **JSR pushes PC−1.** It pushes the address of its own last byte, and `RTS` adds 1. This matters for the "push address and RTS" jump-table trick: push `target-1`.
6. **Read-modify-write double write.** `INC`, `DEC`, `ASL`, `LSR`, `ROL` and `ROR` on memory write the **old** value back once before writing the new one. This matters for I/O registers: `ASL $D019` acknowledges VIC IRQs because of it.
7. **Page-crossing dummy reads.** Indexed reads that cross a page do an extra read from a wrong address. This can trigger side effects on I/O registers such as CIA ICRs.
8. **No signed compare.** `CMP` is unsigned; for signed comparison check `N XOR V` after `SBC`.
9. **Branch range** is −128…+127 bytes. For a longer jump, invert the condition and `JMP`:
   ```asm
        BNE skip
        JMP far_away
   skip:
   ```

---

## 10. Common Code Patterns

### Hello World (C64, BASIC SYS line)
```asm
        * = $0801
        !byte $0B,$08,$0A,$00,$9E,$32,$30,$36,$31,$00,$00,$00  ; 10 SYS2061

        * = $080D
start:  LDX #0
loop:   LDA msg,X
        BEQ done
        JSR $FFD2       ; CHROUT
        INX
        BNE loop
done:   RTS

msg:    !text "HELLO, WORLD!", 13, 0
```

### 16-bit Addition (`res = a + b`)
```asm
        CLC
        LDA a
        ADC b
        STA res
        LDA a+1
        ADC b+1
        STA res+1
```

### 16-bit Subtraction (`res = a - b`)
```asm
        SEC
        LDA a
        SBC b
        STA res
        LDA a+1
        SBC b+1
        STA res+1
```

### 16-bit Compare (unsigned `a < b`?)
```asm
        LDA a+1
        CMP b+1
        BCC a_less      ; high byte smaller
        BNE a_ge        ; high byte bigger
        LDA a
        CMP b
        BCC a_less
a_ge:   ; a >= b
```

### 8×8 → 16-bit Multiply (shift-and-add)
```asm
; in: num1, num2   out: res (lo), res+1 (hi)
mul8:   LDA #0
        LDX #8
        LSR num1
mloop:  BCC noadd
        CLC
        ADC num2
noadd:  ROR A
        ROR num1
        DEX
        BNE mloop
        STA res+1
        LDA num1
        STA res
        RTS
```

### Clear the Screen (1000 bytes)
```asm
        LDA #$20        ; space
        LDX #0
clr:    STA $0400,X
        STA $0500,X
        STA $0600,X
        STA $06E8,X     ; last chunk overlaps, ends at $07E7
        INX
        BNE clr
```

### Memory Copy with (zp),Y (copy N pages)
```asm
; src/dst in zero page $FB/$FC and $FD/$FE, X = pages
copy:   LDY #0
cloop:  LDA ($FB),Y
        STA ($FD),Y
        INY
        BNE cloop
        INC $FC
        INC $FE
        DEX
        BNE cloop
        RTS
```

### Jump Table with RTS Trick
```asm
; A = index (0..n)
dispatch:
        ASL A
        TAX
        LDA table+1,X
        PHA
        LDA table,X
        PHA
        RTS             ; "returns" into the target
table:  !word func0-1, func1-1, func2-1
```

### Raster Interrupt Setup (C64)
```asm
        SEI
        LDA #$7F
        STA $DC0D       ; disable CIA-1 interrupts
        LDA $DC0D       ; acknowledge any pending one
        LDA #$01
        STA $D01A       ; enable the VIC raster IRQ
        LDA #$80
        STA $D012       ; on raster line $80
        LDA $D011
        AND #$7F        ; clear raster bit 8
        STA $D011
        LDA #<irq
        STA $0314
        LDA #>irq
        STA $0315
        CLI
        RTS

irq:    INC $D020
        ASL $D019       ; acknowledge
        JMP $EA31       ; KERNAL IRQ handler
```

### Wait for a Key (KERNAL GETIN)
```asm
wait:   JSR $FFE4       ; GETIN
        BEQ wait        ; A = 0 means no key
```

### Useful KERNAL Routines

| Address | Name   | Function |
|---------|--------|----------|
| `$FFD2` | CHROUT | Print the character in A |
| `$FFE4` | GETIN  | Read a key into A (0 = none) |
| `$FFCF` | CHRIN  | Read from the input device |
| `$FFBA` | SETLFS | Set logical file params |
| `$FFBD` | SETNAM | Set the filename |
| `$FFD5` | LOAD   | Load a file |
| `$FFD8` | SAVE   | Save a file |
| `$FFF0` | PLOT   | Get or set the cursor position |
| `$E544` | —      | Clear the screen |

---

## 11. Appendix: Undocumented ("Illegal") Opcodes

The NMOS 6510 also executes about 105 undocumented opcodes. The stable ones are widely used in C64 demos and games. Assemblers such as ACME (`!cpu 6510`), 64tass and KickAssembler accept these mnemonics.

| Mnemonic | Operation | zp | zp,X | zp,Y | abs | abs,X | abs,Y | (zp,X) | (zp),Y | imm |
|----------|-----------|----|------|------|-----|-------|-------|--------|--------|-----|
| `SLO` | ASL M, then ORA M | `07` | `17` |  | `0F` | `1F` | `1B` | `03` | `13` | |
| `RLA` | ROL M, then AND M | `27` | `37` |  | `2F` | `3F` | `3B` | `23` | `33` | |
| `SRE` | LSR M, then EOR M | `47` | `57` |  | `4F` | `5F` | `5B` | `43` | `53` | |
| `RRA` | ROR M, then ADC M | `67` | `77` |  | `6F` | `7F` | `7B` | `63` | `73` | |
| `SAX` | M = A & X         | `87` |  | `97` | `8F` |  |  | `83` |  | |
| `LAX` | A = X = M         | `A7` |  | `B7` | `AF` |  | `BF` | `A3` | `B3` | (`AB` unstable) |
| `DCP` | DEC M, then CMP M | `C7` | `D7` |  | `CF` | `DF` | `DB` | `C3` | `D3` | |
| `ISC` | INC M, then SBC M | `E7` | `F7` |  | `EF` | `FF` | `FB` | `E3` | `F3` | |
| `ANC` | AND #imm, C = bit 7 | | | | | | | | | `0B` / `2B` |
| `ALR` | AND #imm, then LSR A | | | | | | | | | `4B` |
| `ARR` | AND #imm, then ROR A (odd flags) | | | | | | | | | `6B` |
| `SBX` | X = (A & X) − imm (also called `AXS`) | | | | | | | | | `CB` |
| `SBC` | Same as `$E9`     | | | | | | | | | `EB` |
| `NOP` | Multi-byte NOPs   | `04` `44` `64` | `14` `34` `54` `74` `D4` `F4` | | `0C` | `1C` `3C` `5C` `7C` `DC` `FC` | | | | `80` `82` `89` `C2` `E2` |
| `JAM` | Halts the CPU (also called `KIL`) | `02` `12` `22` `32` `42` `52` `62` `72` `92` `B2` `D2` `F2` | | | | | | | | |

Single-byte implied NOPs: `1A` `3A` `5A` `7A` `DA` `FA`.

```asm
        LAX ($FB),Y     ; load A and X at once
        SAX $D020       ; store A & X
        DCP counter     ; DEC counter + CMP counter in one instruction
        BNE loop
```

Unstable opcodes (`XAA $8B`, `AHX $93/$9F`, `SHY $9C`, `SHX $9E`, `TAS $9B`, `LAS $BB`, `LAX #imm $AB`) depend on chip temperature and production batch. Avoid them.

---

*Every instruction, addressing mode, opcode and timing in this document also applies to the NMOS 6502 (except the `$00/$01` I/O port).*

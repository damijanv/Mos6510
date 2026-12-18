# 6510 Emulator

A Windows (WPF, .NET 10) emulator of the MOS 6510, the CPU of the Commodore 64, with a built-in assembler and a step-by-step debugger.

```
dotnet run --project Mos6510.App      # start the app
dotnet test                            # run the tests
```

## Window

- **Registers** (top left): A, X, Y, SP, PC in hex, decimal and binary, and the status flags N V - B D I Z C. Anything changed by the last step is highlighted.
- **Stack** (top middle): page `$0100–$01FF`. Pushed bytes are shaded blue, the SP slot is marked `◄ SP`, and bytes just written are red.
- **Memory / Screen** (top right), switched with tabs:
  - *Memory*: hex and ASCII dump of all 64 KB. The instruction at PC is yellow and bytes written by the last step are red. You can type an address to go to, or turn on *Follow PC*.
  - *Screen (VIC-II)*: the C64 display as the program draws it, in text or bitmap mode, with a summary line (mode, bank, screen, character or bitmap address, colours, raster line).
- **Program** (bottom): assembly editor with syntax highlighting, the current line, breakpoints, and assembler messages (double-click one to jump to its line).

| Key | Action |
|---|---|
| F7 | Assemble, load and reset |
| F10 / F11 | Step one instruction |
| F5 / F6 | Run / Pause (speed: 1 to 1,000,000 instr/s, real C64 speed, or as fast as possible) |
| F8 | Reset (reload the program into cleared RAM) |
| F9 or margin click | Toggle a breakpoint |
| Ctrl+S | Save the source |

If the source changed, Step or Run re-assembles first. With *Stop at BRK* ticked, BRK ends the program; otherwise it jumps through the IRQ vector at `$FFFE`.

## Assembler syntax

```asm
SCREEN  = $0400          ; constant (also: NAME .equ value)
        *= $C000         ; origin (also: .org $C000)
start:  lda #<message    ; label with colon; <  > take the low / high byte
loop    sta SCREEN,x     ; a label in column 1 needs no colon
        jmp (vector)     ; all 13 addressing modes: #imm zp zp,x abs,y (zp,x) (zp),y ...
        lda $0012        ; a 3-4 digit hex literal forces absolute addressing
data:   .byte 1, $02, %11, 'A', "text"   ; "text" as ASCII
        .scr "HELLO"     ; C64 screen codes (.scrl: a-z → 1-26, A-Z → 65-90)
        .word start, $1234
        .fill 16, $EA
```

Numbers can be written as `$FF`, `0xFF`, `%1010`, `255` or `'A'`, and `*` means the current address. Expressions support `+ - * /` and grouping with `[ ]` or `( )`. Execution starts at the label `start` if there is one, otherwise at the first instruction. Unless the program sets the reset vector itself, the app points it at the start address.

## What is emulated

- All 151 documented opcodes with exact cycle counts, including page-crossing and taken-branch penalties.
- NMOS decimal mode and the `JMP ($xxFF)` page-wrap bug.
- Reset, IRQ (level-triggered, masked by I), NMI, BRK and RTI.
- The 6510 on-chip I/O port: `$00` is the data direction register and `$01` the data register, starting as the KERNAL leaves them (`$2F` / `$37`).
- Memory is 64 KB of flat RAM, with no ROM banking for the CPU, SID or CIA timers. An undocumented opcode halts the CPU.

## Screen (VIC-II)

The VIC-II registers are ordinary RAM at `$D000-$D02E`, so a program controls the screen exactly as on a C64:

- `$D011`: display on (bit 4), bitmap mode (bit 5), extended colour (bit 6), 25/24 rows (bit 3) and Y scroll (bits 0-2).
- `$D016`: multicolour (bit 4), 40/38 columns (bit 3) and X scroll (bits 0-2).
- `$D018`: screen memory (bits 4-7, x $400), character set (bits 1-3, x $800) and bitmap (bit 3, $0000/$2000).
- `$D020`: border colour. `$D021-$D024`: background colours 0-3.
- `$D800-$DBE7`: colour RAM.
- `$DD00` bits 0-1: VIC bank, inverted (CIA 2).
- `$D012` / bit 7 of `$D011`: the current raster line, derived from the CPU cycles (63 cycles per line, 312 lines, PAL).

All five display modes work: standard text, multicolour text, extended background colour text, hires bitmap and multicolour bitmap. The invalid combinations show black. Like the real chip, the VIC sees the character ROM at `$1000-$1FFF` in banks 0 and 2, and RAM everywhere else. After a reset, memory looks as the KERNAL leaves it: a blank screen at `$0400`, light blue on blue, character set 1.

The built-in character ROM is an original 8x8 font in the C64 screen-code layout: both character sets, PETSCII-style graphics and reversed characters. For the genuine look, load your own 4 KB `chargen` dump (VICE includes one) with *Load chargen ROM…*. The app remembers it.

Not emulated: sprites, raster interrupts, and register changes in the middle of a frame (each refresh draws a whole frame from the current state). There is no keyboard either.

## Projects

- `Mos6510.Core`: CPU (`Cpu6510`), `Memory`, `VicII`, `CharacterRom`, `OpcodeTable`, `Assembler`, `Disassembler`.
- `Mos6510.App`: WPF UI. It uses [AvalonEdit](https://github.com/icsharpcode/AvalonEdit) for the editor.
- `Mos6510.Tests`: xUnit tests for the opcodes, flags, cycles, the assembler, a round trip of every opcode through the disassembler and assembler, the VIC-II display modes and raster register, and the sample programs.

To also run [Klaus Dormann's 6502 functional test](https://github.com/Klaus2m5/6502_65C02_functional_tests), set the `KLAUS_6502_TEST` environment variable to the path of `bin_files/6502_functional_test.bin` before running `dotnet test`. The CPU passes it, decimal mode included.

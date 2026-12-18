namespace Mos6510.App;

public static class SampleProgram
{
    public const string Source = """
        ; ------------------------------------------------------------
        ;  6510 emulator - sample program
        ;  F7 assemble   F10 step   F5 run   F6 pause   F8 reset
        ;  F9 or click the left margin to toggle a breakpoint
        ; ------------------------------------------------------------

        SCREEN  = $0400         ; C64 screen memory
        BORDER  = $D020         ; VIC-II border colour register
        COUNT   = 8

                *= $C000

        start:  ldx #$FF        ; initialise the stack pointer
                txs

        ; --- fill $0200-$0207 with the values 0..7 ---
                ldx #0
        fill:   txa
                sta $0200,x
                inx
                cpx #COUNT
                bne fill

        ; --- call a subroutine: A = A * 4 + Y ---
                lda #$05
                ldy #$03
                jsr times4_plus_y
                sta result      ; result = $17

        ; --- stack demo: push three values, pull them back ---
                lda #$11
                pha
                lda #$22
                pha
                lda #$33
                pha
                pla             ; A = $33
                tax
                pla             ; A = $22
                tay
                pla             ; A = $11

        ; --- copy a zero-terminated text to screen memory ---
                ldx #0
        copy:   lda message,x
                beq done
                sta SCREEN,x
                inx
                bne copy

        done:   inc BORDER      ; change the border colour
                brk             ; end of program

        ; Subroutine: A = A * 4 + Y. Keeps X safe on the stack.
        times4_plus_y:
                sta temp
                txa
                pha             ; save X
                lda temp
                asl a           ; * 2
                asl a           ; * 4
                sty temp
                clc
                adc temp
                sta temp
                pla
                tax             ; restore X
                lda temp
                rts

        message: .scr "HELLO 6510!"   ; C64 screen codes
                .byte 0
        result: .byte 0
        temp:   .byte 0
        """;

    public const string TextScreen = """
        ; ------------------------------------------------------------
        ;  Text screen demo - open the "Screen" tab and press Run (F5)
        ;  at "C64 speed". Prints text in colours, shows all 256
        ;  characters, flashes the border using the raster register
        ;  and switches between the two character sets.
        ; ------------------------------------------------------------

        SCREEN  = $0400         ; screen memory (40 x 25 characters)
        COLOUR  = $D800         ; colour RAM
        FRAMES  = $FB           ; zero-page frame counter

                *= $C000

        start:  lda #0
                sta FRAMES
                lda #6          ; blue background
                sta $D021

        ; --- title on row 1, each letter in another colour ---
                ldx #0
        title:  lda text,x
                beq bars
                sta SCREEN+40*1+10,x
                txa
                and #$07
                ora #$01        ; colours 1..7
                sta COLOUR+40*1+10,x
                inx
                bne title

        ; --- 16 reversed spaces (solid blocks) in all colours on row 4 ---
        bars:   ldx #0
        bar:    lda #$A0        ; screen code $80+$20 = reversed space
                sta SCREEN+40*4+12,x
                txa
                sta COLOUR+40*4+12,x
                inx
                cpx #16
                bne bar

        ; --- all 256 characters from row 7 ---
                ldx #0
        chars:  txa
                sta SCREEN+40*7,x
                lda #1          ; white
                sta COLOUR+40*7,x
                inx
                bne chars

        ; --- once per frame: wait for raster line 255 ---
        frame:  lda $D012
                cmp #$FF
                bne frame
        leave:  lda $D012       ; wait until the raster moved on
                cmp #$FF
                beq leave

                inc FRAMES
                lda FRAMES
                and #$0F        ; every 16 frames
                bne check
                inc $D020       ; next border colour
        check:  lda FRAMES
                and #$7F        ; every 128 frames
                bne frame
                lda $D018
                eor #$02        ; toggle character set 1 / 2
                sta $D018
                jmp frame

        text:   .scr "HELLO FROM THE 6510!"
                .byte 0
        """;

    public const string Bitmap = """
        ; ------------------------------------------------------------
        ;  Hires bitmap demo - open the "Screen" tab and press Run (F5)
        ;  at "C64 speed". 320x200 pixels, bitmap at $2000, the colours
        ;  of each 8x8 cell come from screen memory at $0400
        ;  (high nibble = pixel colour, low nibble = background).
        ; ------------------------------------------------------------

        PTR     = $FB           ; zero-page pointer (2 bytes)

                *= $C000

        start:  lda #$3B        ; bitmap mode + display on + 25 rows
                sta $D011
                lda #$18        ; screen at $0400, bitmap at $2000
                sta $D018
                lda #0
                sta $D020       ; black border

        ; --- clear the bitmap: 32 pages from $2000 ---
                lda #<$2000
                sta PTR
                lda #>$2000
                sta PTR+1
                ldx #32
                lda #0
                tay
        clear:  sta (PTR),y
                iny
                bne clear
                inc PTR+1
                dex
                bne clear

        ; --- give every text row its own colours ---
                lda #<$0400
                sta PTR
                lda #>$0400
                sta PTR+1
                ldx #0
        rows:   lda colours,x
                ldy #39
        rowfill: sta (PTR),y
                dey
                bpl rowfill
                clc
                lda PTR
                adc #40
                sta PTR
                bcc nextrow
                inc PTR+1
        nextrow: inx
                cpx #25
                bne rows

        ; --- draw four diagonal lines ---
                ldx #0
        lines:  lda starts,x
                sta PTR
                lda #>$2000
                sta PTR+1
                txa
                pha
                jsr diagonal
                pla
                tax
                inx
                cpx #4
                bne lines
                brk

        ; Draws a 200 pixel diagonal starting at the cell PTR points to.
        ; Each 8x8 cell is 8 bytes; one text row down is 320 bytes, so
        ; the next cell on the diagonal is 320 + 8 = 328 bytes further.
        diagonal:
                ldx #25
        dcell:  ldy #0
                lda #$80        ; leftmost pixel
        dbyte:  pha
                ora (PTR),y
                sta (PTR),y
                pla
                lsr             ; one pixel to the right
                iny             ; one pixel line down
                cpy #8
                bne dbyte
                clc
                lda PTR
                adc #<328
                sta PTR
                lda PTR+1
                adc #>328
                sta PTR+1
                dex
                bne dcell
                rts

        starts: .byte $00, $28, $50, $78    ; x = 0, 40, 80, 120
        colours: .byte $10,$70,$70,$80,$80,$A0,$A0,$20,$20,$40,$40,$E0,$E0
                .byte $60,$60,$E0,$E0,$30,$30,$50,$50,$D0,$D0,$70,$10
        """;

    public static readonly (string Name, string Source)[] All =
    [
        ("Basics: loops, subroutine, stack", Source),
        ("Text screen: colours, charset, raster", TextScreen),
        ("Hires bitmap graphics", Bitmap),
    ];
}

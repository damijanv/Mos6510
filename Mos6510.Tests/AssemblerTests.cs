using Mos6510.Core;

namespace Mos6510.Tests;

public class AssemblerTests
{
    private static byte[] Bytes(string source)
    {
        var r = new Assembler().Assemble("*= $1000\n" + source);
        Assert.True(r.Success, string.Join("\n", r.Errors));
        return r.Lines.SelectMany(l => l.Bytes).ToArray();
    }

    private static void Is(string hex, string source) => Assert.Equal(hex, Convert.ToHexString(Bytes(source)));

    private static AssemblyResult Fails(string source)
    {
        var r = new Assembler().Assemble(source);
        Assert.False(r.Success);
        return r;
    }

    /// <summary>Every opcode: bytes → disassembly → assembler → same bytes.</summary>
    [Fact]
    public void RoundTrip_EveryOpcode()
    {
        foreach (var op in OpcodeTable.All)
        {
            byte[] original = op.Mode == AddressingMode.Relative
                ? new byte[] { op.Code, 0x10 }
                : new byte[] { op.Code, 0x34, 0x12 }[..op.Length];
            var text = Disassembler.Disassemble(a => a - 0x1000 < original.Length ? original[a - 0x1000] : (byte)0, 0x1000).Text;
            var assembled = Bytes(text);
            Assert.True(original.SequenceEqual(assembled), $"{op.Mnemonic} {op.Mode}: '{text}' → {Convert.ToHexString(assembled)}");
        }
    }

    [Fact]
    public void AddressingModes()
    {
        Is("A910", "lda #$10");
        Is("A510", "lda $10");
        Is("AD1000", "lda $0010"); // forced absolute
        Is("B510", "lda $10,x");
        Is("B610", "ldx $10,Y");
        Is("BD3412", "lda $1234,X");
        Is("B91000", "lda $10,y"); // LDA has no zp,Y
        Is("A120", "lda ($20,x)");
        Is("B120", "lda ( $20 ) , y");
        Is("6C0020", "jmp ($2000)");
        Is("0A", "asl");
        Is("0A", "asl a");
        Is("EA", "NOP");
    }

    [Fact]
    public void LabelsAndForwardReferences()
    {
        var r = new Assembler().Assemble("""
                    *= $C000
            start:  ldx #0
            loop    inx
                    bne loop
                    jmp end
                    nop
            end:    rts
            """);
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.Equal(0xC000, r.StartAddress);
        Assert.Equal(0xC002, r.Symbols["loop"]);
        Assert.Equal(0xC009, r.Symbols["END"]);
        var bytes = r.Lines.SelectMany(l => l.Bytes).ToArray();
        Assert.Equal("A200E8D0FD4C09C0EA60", Convert.ToHexString(bytes));
    }

    [Fact]
    public void ForwardReference_UsesAbsoluteEvenIfLaterInZeroPage()
    {
        // 'zp' is unknown in pass 1, so the instruction stays 3 bytes in both passes.
        Is("AD100060", "lda zp\nrts\nzp = $10");
    }

    [Fact]
    public void ConstantsAndExpressions()
    {
        Is("A934A212A00B", """
            ADDR = $1234
            TEN .equ 10
                lda #<ADDR
                ldx #>ADDR
                ldy #TEN+1
            """);
        Is("A90E", "lda #[2+5]*2");
        Is("A941A905A9FF", "lda #'A'\nlda #%101\nlda #-1");
        Is("4C0010", "jmp *");
    }

    [Fact]
    public void DataDirectives()
    {
        Is("010241422C3412EEEEEE",
            ".byte 1, 2, \"AB\", ','\n.word $1234\n.fill 3, $EE");
    }

    [Fact]
    public void Origin_And_LineMaps()
    {
        var r = new Assembler().Assemble("; comment\n*= $2000\nlda #1 ; load\n\n.org $3000\nsta $D020");
        Assert.True(r.Success);
        Assert.Equal(3, r.AddressToLine[0x2000]);
        Assert.Equal(6, r.AddressToLine[0x3000]);
        Assert.Equal((ushort)0x3000, r.LineToAddress[6]);
        Assert.True(r.Writes(0x3002));
        Assert.False(r.Writes(0x3003));
    }

    [Fact]
    public void StartLabel_DefinesStartAddress()
    {
        var r = new Assembler().Assemble("*= $1000\ndata: .byte 1,2\nstart: rts");
        Assert.Equal(0x1002, r.StartAddress);
    }

    [Theory]
    [InlineData("lda", "needs an operand")]
    [InlineData("ldz #1", "Unknown instruction")]
    [InlineData("nop #1", "takes no operand")]
    [InlineData("sta #1", "does not support immediate")]
    [InlineData("stx $1234,x", "does not support indexing")]
    [InlineData("lda ($1234),y", "zero page")]
    [InlineData("lda #256", "does not fit")]
    [InlineData("jmp nowhere", "Undefined symbol 'nowhere'")]
    [InlineData("lbl: nop\nlbl: nop", "already defined")]
    [InlineData("x: nop", "reserved")]
    [InlineData(".foo 1", "Unknown directive")]
    [InlineData("lda #$1G", "Invalid hex number")]
    public void Errors_AreReportedWithMessages(string source, string message)
    {
        var r = Fails(source);
        Assert.Contains(r.Errors, e => e.Message.Contains(message, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Errors_HaveLineNumbers()
    {
        var r = Fails("nop\nnop\nlda #$1000\nnop");
        Assert.Equal(3, r.Errors.Single().Line);
    }

    [Fact]
    public void BranchOutOfRange_IsAnError()
    {
        var r = Fails("*= $1000\nbne far\n.fill 200\nfar: rts");
        Assert.Contains("reaches only", r.Errors.Single().Message);
    }
}

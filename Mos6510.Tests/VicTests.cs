using Mos6510.Core;

namespace Mos6510.Tests;

public class VicTests
{
    private static (Memory Memory, VicII Vic, uint[] Pixels) Machine(long cycles = 0)
    {
        var memory = new Memory();
        VicII.ApplyPowerOnState(memory);
        var vic = new VicII(memory, () => cycles);
        return (memory, vic, new uint[VicII.Width * VicII.Height]);
    }

    /// <summary>Colour of a pixel in the 320x200 display area.</summary>
    private static uint At(uint[] pixels, int x, int y) =>
        pixels[(VicII.BorderTop + y) * VicII.Width + VicII.BorderLeft + x];

    private static uint C(int colour) => VicII.Palette[colour];

    [Fact]
    public void PowerOnState_IsBlueScreenWithLightBlueBorder()
    {
        var (_, vic, px) = Machine();
        vic.Render(px);
        Assert.Equal(C(14), px[0]);              // border
        Assert.Equal(C(6), At(px, 100, 100));    // background (spaces)
        Assert.Equal("Standard text", vic.ModeName);
        Assert.Equal(0x0400, vic.ScreenAddress);
        Assert.Equal(0x1000, vic.CharacterAddress);
        Assert.True(vic.CharactersFromRom);
    }

    [Fact]
    public void StandardText_DrawsCharacterInColourRamColour()
    {
        var (mem, vic, px) = Machine();
        mem.Write(0x0400, 0xA0); // reversed space = solid block, top-left cell
        mem.Write(0xD800, 0x02); // red
        vic.Render(px);
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                Assert.Equal(C(2), At(px, x, y));
        Assert.Equal(C(6), At(px, 8, 0));
    }

    [Fact]
    public void CharacterRom_IsUsedFromBank0_AndRamElsewhere()
    {
        var (mem, vic, px) = Machine();
        var rom = new byte[4096];
        rom[0x20 * 8] = 0xFF; // screen code $20, first line: all pixels on
        vic.CharacterRom = rom;
        mem.Write(0xD800, 0x01);
        vic.Render(px);
        Assert.Equal(C(1), At(px, 3, 0));
        Assert.Equal(C(6), At(px, 3, 1));

        // Characters in RAM at $3000 ($D018 = $1C)
        mem.Write(0xD018, 0x1C);
        mem.Write(0x3000 + 0x20 * 8 + 1, 0x80);
        vic.Render(px);
        Assert.Equal(C(6), At(px, 3, 0));
        Assert.Equal(C(1), At(px, 0, 1));
    }

    [Fact]
    public void HiresBitmap_UsesScreenNibblesAsColours()
    {
        var (mem, vic, px) = Machine();
        mem.Write(0xD011, 0x3B);
        mem.Write(0xD018, 0x18); // bitmap at $2000
        mem.Write(0x0400, 0x52); // pixel colour 5 (green), background 2 (red)
        mem.Write(0x2000, 0x80); // leftmost pixel of the first line
        vic.Render(px);
        Assert.Equal("Hires bitmap", vic.ModeName);
        Assert.Equal(C(5), At(px, 0, 0));
        Assert.Equal(C(2), At(px, 1, 0));
    }

    [Fact]
    public void MulticolourBitmap_UsesFourColoursPerCell()
    {
        var (mem, vic, px) = Machine();
        mem.Write(0xD011, 0x3B);
        mem.Write(0xD016, 0xD8);
        mem.Write(0xD018, 0x18);
        mem.Write(0xD021, 0x00);
        mem.Write(0x0400, 0x34);
        mem.Write(0xD800, 0x07);
        mem.Write(0x2000, 0b00_01_10_11);
        vic.Render(px);
        Assert.Equal(C(0), At(px, 0, 0));
        Assert.Equal(C(0), At(px, 1, 0)); // double-wide pixels
        Assert.Equal(C(3), At(px, 2, 0));
        Assert.Equal(C(4), At(px, 4, 0));
        Assert.Equal(C(7), At(px, 6, 0));
    }

    [Fact]
    public void MulticolourText_OnlyForColourRamValues8To15()
    {
        var (mem, vic, px) = Machine();
        var rom = new byte[4096];
        rom[1 * 8] = 0b11_10_01_00;
        vic.CharacterRom = rom;
        mem.Write(0xD016, 0xD8);
        mem.Write(0xD021, 0); mem.Write(0xD022, 1); mem.Write(0xD023, 2);
        mem.Write(0x0400, 1); mem.Write(0xD800, 0x0D);   // multicolour cell, colour 5
        mem.Write(0x0401, 1); mem.Write(0xD801, 0x05);   // hires cell, colour 5
        vic.Render(px);
        Assert.Equal(C(5), At(px, 0, 0));
        Assert.Equal(C(2), At(px, 2, 0));
        Assert.Equal(C(1), At(px, 4, 0));
        Assert.Equal(C(0), At(px, 6, 0));
        Assert.Equal(C(5), At(px, 8, 0));  // hires: bit 7 set
        Assert.Equal(C(0), At(px, 12, 0)); // hires: bit 3 clear
    }

    [Fact]
    public void ExtendedBackground_ChoosesBackgroundFromTopBits()
    {
        var (mem, vic, px) = Machine();
        mem.Write(0xD011, 0x5B);
        mem.Write(0xD024, 0x07);
        mem.Write(0x0400, 0xE0); // bits 7-6 = 3 → $D024, character $20 (space)
        vic.Render(px);
        Assert.Equal(C(7), At(px, 0, 0));
    }

    [Fact]
    public void DisplayOff_And_InvalidMode()
    {
        var (mem, vic, px) = Machine();
        mem.Write(0xD011, 0x0B);
        vic.Render(px);
        Assert.Equal(C(14), At(px, 100, 100));

        mem.Write(0xD011, 0x7B); // ECM + BMM
        vic.Render(px);
        Assert.Equal(C(0), At(px, 100, 100));
    }

    [Fact]
    public void ScrollingAnd38Columns()
    {
        var (mem, vic, px) = Machine();
        mem.Write(0x0400, 0xA0);
        mem.Write(0xD800, 0x01);
        mem.Write(0xD016, 0xC3); // 38 columns, XSCROLL 3
        vic.Render(px);
        Assert.Equal(C(14), At(px, 0, 0));  // covered by the border
        Assert.Equal(C(1), At(px, 8, 0));   // block shifted right by 3: x 3..10
        Assert.Equal(C(6), At(px, 11, 0));
    }

    [Fact]
    public void VicBank_ComesFromCia2()
    {
        var (mem, vic, _) = Machine();
        mem.Write(0xDD00, 0x95); // bits 01 → bank 2 ($8000)
        Assert.Equal(2, vic.Bank);
        Assert.Equal(0x8400, vic.ScreenAddress);
        Assert.True(vic.CharactersFromRom);
        mem.Write(0xDD00, 0x96); // bank 1: no character ROM
        Assert.False(vic.CharactersFromRom);
    }

    [Fact]
    public void RasterRegister_FollowsCpuCycles()
    {
        long cycles = 0;
        var memory = new Memory();
        VicII.ApplyPowerOnState(memory);
        _ = new VicII(memory, () => cycles);

        cycles = 63 * 100;
        Assert.Equal(100, memory.Read(0xD012));
        Assert.Equal(0, memory.Read(0xD011) & 0x80);

        cycles = 63 * 300 + 10;
        Assert.Equal(300 & 0xFF, memory.Read(0xD012));
        Assert.Equal(0x80, memory.Read(0xD011) & 0x80);
        Assert.Equal(0x1B, memory.Read(0xD011) & 0x7F);
    }

    [Fact]
    public void BuiltInRom_HasBothSetsAndReversedCharacters()
    {
        var rom = CharacterRom.CreateBuiltIn();
        Assert.Equal(4096, rom.Length);
        for (int i = 0; i < 8; i++)
        {
            Assert.Equal(0, rom[0x20 * 8 + i]);           // space
            Assert.Equal(0xFF, rom[0xA0 * 8 + i]);        // reversed space
        }
        Assert.NotEqual(rom.AsSpan(1 * 8, 8).ToArray(), rom.AsSpan(0x800 + 1 * 8, 8).ToArray()); // 'A' vs 'a'
        Assert.Equal(rom.AsSpan(1 * 8, 8).ToArray(), rom.AsSpan(0x800 + 65 * 8, 8).ToArray());   // 'A' in set 2
    }

    [Fact]
    public void ScreenCodeDirectives()
    {
        var r = new Assembler().Assemble("*= $1000\n.scr \"AZaz@ 1!\"\n.scrl \"aA\"");
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.Equal("011A011A0020312101 41".Replace(" ", ""), Convert.ToHexString(r.Lines.SelectMany(l => l.Bytes).ToArray()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ScreenSamples_AssembleAndRun(int index)
    {
        var result = new Assembler().Assemble(Mos6510.App.SampleProgram.All[index].Source);
        Assert.True(result.Success, string.Join("\n", result.Errors));

        var memory = new Memory();
        VicII.ApplyPowerOnState(memory);
        result.LoadInto(memory);
        memory.Load(Cpu6510.ResetVector, [(byte)result.StartAddress, (byte)(result.StartAddress >> 8)]);
        var cpu = new Cpu6510(memory);
        var vic = new VicII(memory, () => cpu.Cycles);
        cpu.Reset();

        // Run 10 frames worth of cycles (or until BRK).
        while (cpu.Cycles < VicII.CyclesPerFrame * 10 && memory.Read(cpu.PC) != 0x00)
        {
            cpu.Step();
            Assert.False(cpu.Jammed);
        }

        var px = new uint[VicII.Width * VicII.Height];
        vic.Render(px);
        if (index == 1)
        {
            Assert.Equal(8, memory.Read(0x0400 + 40 + 10));   // 'H'
            Assert.True(memory.Read(0xFB) >= 2);             // frames counted via the raster register
        }
        else
        {
            Assert.Equal(0x00, memory.Read(cpu.PC));         // reached BRK
            Assert.Equal("Hires bitmap", vic.ModeName);
            Assert.Equal(VicII.Palette[1], At(px, 0, 0));    // diagonal pixel, white on black (row 0 colour $10)
            Assert.Equal(VicII.Palette[1], At(px, 199, 199));   // end of the first diagonal (row 24 colour $10)
            Assert.Equal(VicII.Palette[1], At(px, 40, 0));      // second diagonal starts at x = 40
            Assert.Equal(VicII.Palette[0], At(px, 1, 0));
        }
    }
}

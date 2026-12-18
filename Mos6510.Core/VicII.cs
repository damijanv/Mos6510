namespace Mos6510.Core;

/// <summary>
/// A frame-based model of the C64's VIC-II (PAL 6569) video chip.
/// <para>
/// The registers live in RAM at $D000-$D02E (the flat memory model has no separate I/O chips),
/// so a program sets the mode by writing $D011, $D016, $D018, $D020-$D024 as on a real C64.
/// The VIC bank comes from CIA 2 port A ($DD00, bits 0-1 inverted) and colour RAM is at $D800.
/// Like the real chip, the VIC sees the character ROM at $1000-$1FFF in banks 0 and 2.
/// </para>
/// <para>
/// Supported: standard and multicolour text, extended background colour text, hires and multicolour
/// bitmap, the invalid modes (black), display enable, X/Y fine scrolling, 38-column and 24-row border.
/// <see cref="Render"/> draws a whole frame from the current state, so effects that change registers
/// in the middle of a frame (raster splits) are not shown. Reading $D012 / bit 7 of $D011 returns the
/// current raster line (63 cycles per line, 312 lines per frame). Sprites are not emulated.
/// </para>
/// </summary>
public sealed class VicII
{
    public const int Width = 384;         // 32 px border + 320 + 32 px border
    public const int Height = 272;        // 36 px border + 200 + 36 px border
    public const int BorderLeft = 32;
    public const int BorderTop = 36;
    public const int CyclesPerLine = 63;
    public const int LinesPerFrame = 312;
    public const int CyclesPerFrame = CyclesPerLine * LinesPerFrame;

    /// <summary>The 16 C64 colours as 0xAARRGGBB ("Pepto" PAL palette).</summary>
    public static readonly uint[] Palette =
    [
        0xFF000000, 0xFFFFFFFF, 0xFF68372B, 0xFF70A4B2, 0xFF6F3D86, 0xFF588D43, 0xFF352879, 0xFFB8C76F,
        0xFF6F4F25, 0xFF433900, 0xFF9A6759, 0xFF444444, 0xFF6C6C6C, 0xFF9AD284, 0xFF6C5EB5, 0xFF959595,
    ];

    public static readonly string[] ColorNames =
    [
        "black", "white", "red", "cyan", "purple", "green", "blue", "yellow",
        "orange", "brown", "light red", "dark grey", "grey", "light green", "light blue", "light grey",
    ];

    private readonly Memory _memory;
    private readonly Func<long> _cycles;
    private byte[] _characterRom = Core.CharacterRom.CreateBuiltIn();

    public VicII(Memory memory, Func<long> cycles)
    {
        _memory = memory;
        _cycles = cycles;
        memory.IoRead = ReadRegister;
    }

    /// <summary>The 4 KB character generator the VIC sees at $1000/$1800 in banks 0 and 2.</summary>
    public byte[] CharacterRom
    {
        get => _characterRom;
        set
        {
            if (value.Length != Core.CharacterRom.Size)
                throw new ArgumentException($"A character ROM must be exactly {Core.CharacterRom.Size} bytes.");
            _characterRom = value;
        }
    }

    public void UseBuiltInCharacterRom() => _characterRom = Core.CharacterRom.CreateBuiltIn();

    /// <summary>Current raster line, derived from the CPU cycle counter.</summary>
    public int RasterLine => (int)(_cycles() / CyclesPerLine % LinesPerFrame);

    /// <summary>Completed frames since the last reset.</summary>
    public long Frame => _cycles() / CyclesPerFrame;

    /// <summary>
    /// Puts memory into the state the C64 KERNAL leaves after power-on: blank screen at $0400,
    /// light blue text on blue, character set 1, VIC bank 0.
    /// </summary>
    public static void ApplyPowerOnState(Memory memory)
    {
        Span<byte> spaces = stackalloc byte[1000];
        spaces.Fill(0x20);
        memory.Load(0x0400, spaces);
        Span<byte> colours = stackalloc byte[1000];
        colours.Fill(0x0E);
        memory.Load(0xD800, colours);

        memory.Load(0xD011, [0x1B]); // display on, 25 rows, YSCROLL 3
        memory.Load(0xD016, [0xC8]); // 40 columns, XSCROLL 0
        memory.Load(0xD018, [0x15]); // screen $0400, characters $1000 (ROM set 1)
        memory.Load(0xD020, [0x0E, 0x06, 0x01, 0x02, 0x03]); // border, background 0-3
        memory.Load(0xDD00, [0x97]); // CIA 2 port A: VIC bank 0
        memory.Load(0xDD02, [0x3F]);
    }

    private byte? ReadRegister(ushort address)
    {
        switch (address)
        {
            case 0xD011:
                return (byte)((_memory.PeekRam(0xD011) & 0x7F) | ((RasterLine & 0x100) >> 1));
            case 0xD012:
                return (byte)RasterLine;
            default:
                return null;
        }
    }

    // ---------------- Register decoding ----------------

    private byte Reg(int offset) => _memory.PeekRam((ushort)(0xD000 + offset));

    public int Bank => 3 - (_memory.PeekRam(0xDD00) & 3);
    public int ScreenAddress => Bank * 0x4000 + ((Reg(0x18) >> 4) & 0x0F) * 0x400;
    public int CharacterAddress => Bank * 0x4000 + ((Reg(0x18) >> 1) & 0x07) * 0x800;
    public int BitmapAddress => Bank * 0x4000 + ((Reg(0x18) & 0x08) != 0 ? 0x2000 : 0);

    public bool DisplayEnabled => (Reg(0x11) & 0x10) != 0;
    public bool ExtendedColor => (Reg(0x11) & 0x40) != 0;
    public bool BitmapMode => (Reg(0x11) & 0x20) != 0;
    public bool MultiColor => (Reg(0x16) & 0x10) != 0;

    /// <summary>True if the character generator is the ROM (banks 0 and 2, $1000-$1FFF).</summary>
    public bool CharactersFromRom => Bank is 0 or 2 && (CharacterAddress & 0x3FFF) is 0x1000 or 0x1800;

    public string ModeName => (ExtendedColor, BitmapMode, MultiColor) switch
    {
        (false, false, false) => "Standard text",
        (false, false, true) => "Multicolour text",
        (false, true, false) => "Hires bitmap",
        (false, true, true) => "Multicolour bitmap",
        (true, false, false) => "Extended background colour text",
        _ => "Invalid mode (black)",
    };

    /// <summary>One-line summary of the VIC state for the UI.</summary>
    public string Describe()
    {
        string data = BitmapMode
            ? $"bitmap ${BitmapAddress:X4}"
            : $"chars ${CharacterAddress:X4}{(CharactersFromRom ? (((CharacterAddress & 0x800) != 0) ? " (ROM set 2)" : " (ROM set 1)") : "")}";
        string display = DisplayEnabled ? "" : " · display OFF";
        return $"{ModeName}{display} · bank {Bank} · screen ${ScreenAddress:X4} · {data} · " +
               $"border {ColorNames[Reg(0x20) & 15]} · background {ColorNames[Reg(0x21) & 15]} · raster {RasterLine}";
    }

    /// <summary>What the VIC reads at a 16-bit address: RAM, or the character ROM in banks 0 and 2.</summary>
    private byte VicRead(int address)
    {
        address &= 0xFFFF;
        int inBank = address & 0x3FFF;
        int bank = address >> 14;
        if (bank is 0 or 2 && inBank is >= 0x1000 and < 0x2000)
            return _characterRom[inBank - 0x1000];
        return _memory.PeekRam((ushort)address);
    }

    // ---------------- Rendering ----------------

    /// <summary>Draws one frame (<see cref="Width"/> x <see cref="Height"/> pixels, 0xAARRGGBB) into <paramref name="pixels"/>.</summary>
    public void Render(uint[] pixels)
    {
        if (pixels.Length < Width * Height) throw new ArgumentException("Pixel buffer too small.");

        uint border = Palette[Reg(0x20) & 15];
        Array.Fill(pixels, border, 0, Width * Height);
        if (!DisplayEnabled) return;

        byte d011 = Reg(0x11), d016 = Reg(0x16);
        bool ecm = (d011 & 0x40) != 0, bmm = (d011 & 0x20) != 0, mcm = (d016 & 0x10) != 0;
        bool rows25 = (d011 & 0x08) != 0, columns40 = (d016 & 0x08) != 0;
        int xScroll = d016 & 7, yScroll = (d011 & 7) - 3;

        var background = new uint[4];
        for (int i = 0; i < 4; i++) background[i] = Palette[Reg(0x21 + i) & 15];

        int screen = ScreenAddress, chars = CharacterAddress, bitmap = BitmapAddress;
        bool invalid = ecm && (bmm || mcm);

        for (int py = 0; py < 200; py++)
        {
            int sy = py - yScroll;
            int rowStart = (BorderTop + py) * Width + BorderLeft;
            for (int px = 0; px < 320; px++)
            {
                int sx = px - xScroll;
                uint color;
                if (sx < 0 || sy < 0 || sy >= 200) color = background[0];
                else if (invalid) color = Palette[0];
                else color = PixelAt(sx, sy, ecm, bmm, mcm, screen, chars, bitmap, background);
                pixels[rowStart + px] = color;
            }
        }

        // 38-column mode covers 7 pixels left and 9 right; 24-row mode covers 4 pixels top and bottom.
        if (!columns40)
        {
            for (int py = 0; py < 200; py++)
            {
                int row = (BorderTop + py) * Width + BorderLeft;
                Array.Fill(pixels, border, row, 7);
                Array.Fill(pixels, border, row + 311, 9);
            }
        }
        if (!rows25)
        {
            for (int i = 0; i < 4; i++)
            {
                Array.Fill(pixels, border, (BorderTop + i) * Width + BorderLeft, 320);
                Array.Fill(pixels, border, (BorderTop + 196 + i) * Width + BorderLeft, 320);
            }
        }
    }

    private uint PixelAt(int sx, int sy, bool ecm, bool bmm, bool mcm, int screen, int chars, int bitmap, uint[] background)
    {
        int cell = (sy >> 3) * 40 + (sx >> 3);
        int line = sy & 7;
        int bit = sx & 7;
        byte screenByte = VicRead(screen + cell);
        int colorNibble = _memory.PeekRam((ushort)(0xD800 + cell)) & 0x0F;

        if (bmm)
        {
            byte bits = VicRead(bitmap + cell * 8 + line);
            if (!mcm)
                return Palette[(bits & (0x80 >> bit)) != 0 ? screenByte >> 4 : screenByte & 0x0F];

            return ((bits >> (6 - (bit & 6))) & 3) switch
            {
                0 => background[0],
                1 => Palette[screenByte >> 4],
                2 => Palette[screenByte & 0x0F],
                _ => Palette[colorNibble],
            };
        }

        int code = screenByte;
        uint bg = background[0];
        if (ecm)
        {
            bg = background[code >> 6];
            code &= 0x3F;
        }
        byte glyph = VicRead(chars + code * 8 + line);

        if (mcm && (colorNibble & 0x08) != 0)
        {
            return ((glyph >> (6 - (bit & 6))) & 3) switch
            {
                0 => background[0],
                1 => background[1],
                2 => background[2],
                _ => Palette[colorNibble & 0x07],
            };
        }

        int fg = mcm ? colorNibble & 0x07 : colorNibble;
        return (glyph & (0x80 >> bit)) != 0 ? Palette[fg] : bg;
    }
}

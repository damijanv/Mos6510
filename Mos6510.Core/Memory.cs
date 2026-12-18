namespace Mos6510.Core;

/// <summary>What the CPU sees: 16-bit address bus, 8-bit data bus.</summary>
public interface IBus
{
    byte Read(ushort address);
    void Write(ushort address, byte value);
}

/// <summary>
/// 64 KB of flat RAM plus the 6510's on-chip I/O port:
/// $0000 = data direction register (1 = output), $0001 = port data.
/// Writes to $00/$01 also land in the RAM underneath, as on a real C64.
/// Remembers which addresses were written since the last <see cref="ClearChanges"/>, for the UI.
/// </summary>
public sealed class Memory : IBus
{
    private readonly byte[] _ram = new byte[0x10000];
    private readonly HashSet<ushort> _changed = new();

    /// <summary>6510 port data direction register ($00).</summary>
    public byte PortDirection { get; private set; }

    /// <summary>Value written to the 6510 port data register ($01).</summary>
    public byte PortData { get; private set; }

    /// <summary>
    /// Levels on the port pins that are configured as inputs. Only 6 pins exist (P0..P5).
    /// Default: P0-P2 pulled high, P4 high (cassette sense, no button pressed).
    /// </summary>
    public byte PortInput { get; set; } = 0x17;

    public Memory() => Clear();

    /// <summary>Addresses written since the last call to <see cref="ClearChanges"/>.</summary>
    public IReadOnlySet<ushort> ChangedAddresses => _changed;

    public void ClearChanges() => _changed.Clear();

    /// <summary>Fills RAM with zeros and sets the I/O port to the values the C64 KERNAL leaves there.</summary>
    public void Clear()
    {
        Array.Clear(_ram);
        PortDirection = 0x2F;
        PortData = 0x37;
        _ram[0] = PortDirection;
        _ram[1] = PortData;
        _changed.Clear();
    }

    /// <summary>
    /// Optional handler for reads in the I/O area $D000-$DFFF (e.g. the VIC-II raster register).
    /// Returning null falls back to the RAM value.
    /// </summary>
    public Func<ushort, byte?>? IoRead { get; set; }

    public byte Read(ushort address)
    {
        if (address >= 0xD000 && address <= 0xDFFF && IoRead?.Invoke(address) is byte io)
            return io;
        return address switch
        {
            0x0000 => PortDirection,
            // Output pins read back what was written, input pins read the external level. P6/P7 do not exist.
            0x0001 => (byte)(((PortData & PortDirection) | (PortInput & ~PortDirection)) & 0x3F),
            _ => _ram[address],
        };
    }

    /// <summary>The raw RAM byte, ignoring the I/O port and I/O handlers (what the VIC-II sees).</summary>
    public byte PeekRam(ushort address) => _ram[address];

    public void Write(ushort address, byte value)
    {
        if (address == 0x0000) PortDirection = value;
        else if (address == 0x0001) PortData = value;
        _ram[address] = value;
        _changed.Add(address);
    }

    /// <summary>Reads without side effects (for the UI). Same as <see cref="Read"/> for this memory.</summary>
    public byte Peek(ushort address) => Read(address);

    /// <summary>Copies bytes into RAM without recording them as changes.</summary>
    public void Load(ushort address, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            ushort a = (ushort)(address + i);
            if (a == 0x0000) PortDirection = data[i];
            else if (a == 0x0001) PortData = data[i];
            _ram[a] = data[i];
        }
    }
}

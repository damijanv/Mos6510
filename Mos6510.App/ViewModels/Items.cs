namespace Mos6510.App.ViewModels;

/// <summary>One CPU register shown in the Registers panel.</summary>
public sealed class RegisterItem(string name, int bits, string description) : ObservableObject
{
    private int _value;
    private bool _changed;

    public string Name { get; } = name;
    public string Description { get; } = description;
    public int Bits { get; } = bits;

    public int Value
    {
        get => _value;
        private set
        {
            if (!SetField(ref _value, value)) return;
            OnPropertyChanged(nameof(Hex));
            OnPropertyChanged(nameof(Dec));
            OnPropertyChanged(nameof(Bin));
        }
    }

    public bool Changed { get => _changed; private set => SetField(ref _changed, value); }

    public string Hex => Bits == 8 ? $"${Value:X2}" : $"${Value:X4}";
    public string Dec => Value.ToString();

    public string Bin
    {
        get
        {
            string bin = Convert.ToString(Value, 2).PadLeft(Bits, '0');
            return Bits == 8 ? $"{bin[..4]} {bin[4..]}" : $"{bin[..8]} {bin[8..]}";
        }
    }

    public void Update(int value, int previous)
    {
        Value = value;
        Changed = value != previous;
    }
}

/// <summary>One bit of the status register.</summary>
public sealed class FlagItem(string name, int bit, string description) : ObservableObject
{
    private bool _isSet;
    private bool _changed;

    public string Name { get; } = name;
    public int Bit { get; } = bit;
    public string Description { get; } = description;

    public bool IsSet { get => _isSet; private set => SetField(ref _isSet, value); }
    public bool Changed { get => _changed; private set => SetField(ref _changed, value); }

    public void Update(byte p, byte previous)
    {
        IsSet = (p & (1 << Bit)) != 0;
        Changed = ((p ^ previous) & (1 << Bit)) != 0;
    }
}

/// <summary>One byte of the stack page ($0100-$01FF).</summary>
public sealed class StackEntry(ushort address) : ObservableObject
{
    private byte _value;
    private bool _isSp;
    private bool _isUsed;
    private bool _changed;

    public ushort Address { get; } = address;
    public string AddressText => $"${Address:X4}";

    public byte Value
    {
        get => _value;
        private set
        {
            if (SetField(ref _value, value)) OnPropertyChanged(nameof(ValueText));
        }
    }

    public string ValueText => $"{Value:X2}";

    /// <summary>The SP points here: the next push writes this byte.</summary>
    public bool IsSp { get => _isSp; private set => SetField(ref _isSp, value); }

    /// <summary>Holds pushed data (above the SP).</summary>
    public bool IsUsed { get => _isUsed; private set => SetField(ref _isUsed, value); }

    public bool Changed { get => _changed; private set => SetField(ref _changed, value); }

    public void Update(byte value, byte sp, bool changed)
    {
        Value = value;
        int low = Address & 0xFF;
        IsSp = low == sp;
        IsUsed = low > sp;
        Changed = changed;
    }
}

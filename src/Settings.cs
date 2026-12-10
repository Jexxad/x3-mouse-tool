using System.Text.Json;

namespace X3Tool;

public sealed class MacroEvent
{
    public byte Code { get; set; }   // HID usage, or 0xF1..0xF5 for mouse buttons
    public bool Up { get; set; }
    public int DelayMs { get; set; } = 50;
}

public sealed class Macro
{
    public int Mode { get; set; }    // 0 = play N times, 1 = until any key, 2 = while held
    public int Loops { get; set; } = 1;
    public List<MacroEvent> Events { get; set; } = [];
}

public sealed class ButtonSlot
{
    public int Action { get; set; }
    public byte Modifiers { get; set; } // shortcut: bit0 Ctrl, bit1 Shift, bit2 Alt, bit3 Win
    public byte Key { get; set; }       // shortcut: HID usage
    public Macro Macro { get; set; } = new();
}

public sealed class Settings
{
    public int[] Dpi { get; set; } = [800, 1600, 2400, 3200, 5000, 26000];
    public int ActiveStage { get; set; } = 1;
    public int PollIndex { get; set; } = 3;
    public int LiftOff { get; set; }          // 0 = 1 mm, 1 = 2 mm
    public bool Ripple { get; set; }
    public bool AngleSnap { get; set; }
    public bool MotionSync { get; set; }
    public int DebounceMs { get; set; } = 4;  // 2..25
    public int LightOff { get; set; } = 1;    // 1..60, x0.5 min
    public int DeepSleepMin { get; set; } = 10; // 1..60
    public ButtonSlot[] Buttons { get; set; } =
        Protocol.DefaultActions.Select(a => new ButtonSlot { Action = a }).ToArray();

    public Settings Clone() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this))!;
}

// Last-applied state: settings plus the exact bytes the mouse accepted per section.
public sealed class Store
{
    public Settings Settings { get; set; } = new();
    public Dictionary<string, byte[]> Sent { get; set; } = [];

    static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "X3Tool", "settings.json");

    public static Store Load()
    {
        try
        {
            var s = JsonSerializer.Deserialize<Store>(File.ReadAllText(Path));
            if (s is { Settings.Dpi.Length: 6, Settings.Buttons.Length: 18 }) return s;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, JsonSerializer.Serialize(this));
    }
}

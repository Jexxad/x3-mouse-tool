using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace X3Tool;

// Press the key combination; modifiers come from the checkboxes or from what is held.
sealed class ShortcutDialog : ContentDialog
{
    public byte Modifiers { get; private set; }
    public byte Key { get; private set; }
    readonly CheckBox[] mods = new[] { "Ctrl", "Shift", "Alt", "Win" }.Select(t => new CheckBox { Content = t, MinWidth = 0 }).ToArray();

    public ShortcutDialog(byte modifiers, byte key)
    {
        Title = "Assign shortcut";
        PrimaryButtonText = "Save"; CloseButtonText = "Cancel"; DefaultButton = ContentDialogButton.Primary;
        Modifiers = modifiers; Key = key;
        for (int i = 0; i < 4; i++) mods[i].IsChecked = (modifiers & (1 << i)) != 0;
        var keyBox = new TextBox { IsReadOnly = true, PlaceholderText = "Click here, then press a key", Header = "Key" };
        if (key != 0) keyBox.Text = Protocol.CodeName(key);
        IsPrimaryButtonEnabled = key != 0;
        keyBox.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            if (e.Key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows
                or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.LeftShift or VirtualKey.RightShift
                or VirtualKey.LeftMenu or VirtualKey.RightMenu) return;
            if (Protocol.HidFromVk((int)e.Key) is not { } hid) return;
            Key = hid; keyBox.Text = Protocol.CodeName(hid);
            if (Down(VirtualKey.Control)) mods[0].IsChecked = true;
            if (Down(VirtualKey.Shift)) mods[1].IsChecked = true;
            if (Down(VirtualKey.Menu)) mods[2].IsChecked = true;
            IsPrimaryButtonEnabled = true;
        };
        PrimaryButtonClick += (_, _) => Modifiers = (byte)mods.Select((c, i) => c.IsChecked == true ? 1 << i : 0).Sum();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var m in mods) row.Children.Add(m);
        var root = new StackPanel { Spacing = 12, MinWidth = 360 };
        root.Children.Add(row); root.Children.Add(keyBox);
        Content = root;
    }

    static bool Down(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down);
}

sealed class MacroDialog : ContentDialog
{
    public Macro Result { get; }
    public string? MacroName { get; private set; }
    readonly ListView list = new() { SelectionMode = ListViewSelectionMode.Extended, Height = 260 };
    readonly NumberBox delay = new() { Minimum = 1, Maximum = 60000, Value = 50, SmallChange = 10, Header = "Delay (ms)",
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, MinWidth = 120 };
    readonly ToggleButton record = new() { Content = "Record" };
    readonly TextBlock count = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly System.Diagnostics.Stopwatch clock = new();
    InputHook? hook;

    public MacroDialog(Macro m, string? name = null)
    {
        Title = name is null ? "Macro" : "Edit macro";
        var nameBox = new TextBox { Header = "Name", Text = name ?? "" };
        PrimaryButtonText = "Save"; CloseButtonText = "Cancel"; DefaultButton = ContentDialogButton.Primary;
        Resources["ContentDialogMaxWidth"] = 640.0;
        Result = new Macro { Mode = m.Mode, Loops = m.Loops, Events = m.Events.Select(e => new MacroEvent { Code = e.Code, Up = e.Up, DelayMs = e.DelayMs }).ToList() };

        var mode = new ComboBox { Header = "Playback", MinWidth = 260 };
        foreach (var t in new[] { "Play the number of times", "Play until any key is pressed", "Play while held" }) mode.Items.Add(t);
        mode.SelectedIndex = Math.Clamp(m.Mode, 0, 2);
        var loops = new NumberBox { Header = "Times", Minimum = 1, Maximum = 255, Value = Math.Clamp(m.Loops, 1, 255),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, MinWidth = 100 };
        var mouseBtn = new ComboBox { MinWidth = 160 };
        foreach (var c in Protocol.MouseCodes) mouseBtn.Items.Add(c.Name);
        mouseBtn.SelectedIndex = 0;

        var addMouse = new Button { Content = "Add click" };
        var setDelay = new Button { Content = "Set delay", VerticalAlignment = VerticalAlignment.Bottom };
        var del = new Button { Content = "Delete", VerticalAlignment = VerticalAlignment.Bottom };
        var clear = new Button { Content = "Clear", VerticalAlignment = VerticalAlignment.Bottom };

        PrimaryButtonClick += (_, _) => MacroName = string.IsNullOrWhiteSpace(nameBox.Text) ? name : nameBox.Text.Trim();
        PrimaryButtonClick += (_, _) => { Result.Mode = mode.SelectedIndex; Result.Loops = double.IsNaN(loops.Value) ? 1 : (int)loops.Value; };
        record.Checked += (_, _) => { record.Content = "Stop"; clock.Restart(); var dq = DispatcherQueue;
            var stop = record.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, record.ActualWidth, record.ActualHeight));
            hook = new InputHook((c, up) => dq.TryEnqueue(() => Record(c, up)), stop, XamlRoot.RasterizationScale); }; // hook runs on its own thread
        record.Unchecked += (_, _) => { record.Content = "Record"; hook?.Dispose(); hook = null; };
        Closed += (_, _) => { hook?.Dispose(); hook = null; };
        ToolTipService.SetToolTip(record, "Records keys and mouse buttons anywhere, including this window. Clicks on Stop are left out.");
        addMouse.Click += (_, _) =>
        {
            byte code = Protocol.MouseCodes[mouseBtn.SelectedIndex].Code;
            Add(new MacroEvent { Code = code, DelayMs = Delay() });
            Add(new MacroEvent { Code = code, Up = true, DelayMs = Delay() });
        };
        setDelay.Click += (_, _) => { foreach (var i in Selected()) Result.Events[i].DelayMs = Delay(); Refill(); };
        del.Click += (_, _) => { foreach (var i in Selected().OrderDescending()) Result.Events.RemoveAt(i); Refill(); };
        clear.Click += (_, _) => { Result.Events.Clear(); Refill(); };
        // The hook records keys; swallowing them here stops Esc/Enter/Tab from acting on the dialog meanwhile.
        PreviewKeyDown += (_, e) => e.Handled |= record.IsChecked == true;
        PreviewKeyUp += (_, e) => e.Handled |= record.IsChecked == true;

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(mode); top.Children.Add(loops);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        tools.Children.Add(record); tools.Children.Add(mouseBtn); tools.Children.Add(addMouse);
        var edit = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        edit.Children.Add(delay); edit.Children.Add(setDelay); edit.Children.Add(del); edit.Children.Add(clear);
        var root = new StackPanel { Spacing = 12, MinWidth = 520 };
        if (name is not null) root.Children.Add(nameBox);
        root.Children.Add(top); root.Children.Add(tools); root.Children.Add(list); root.Children.Add(edit); root.Children.Add(count);
        Content = root;
        Refill();
    }

    int Delay() => double.IsNaN(delay.Value) ? 50 : (int)delay.Value;
    IEnumerable<int> Selected() => list.SelectedRanges.SelectMany(r => Enumerable.Range(r.FirstIndex, (int)r.Length)).ToList();

    void Record(byte hid, bool up)
    {
        var last = Result.Events.LastOrDefault();
        if (!up && last is { Up: false } && last.Code == hid) return; // ignore key auto-repeat
        if (last is not null) last.DelayMs = Math.Max(1, (int)clock.ElapsedMilliseconds);
        clock.Restart();
        Add(new MacroEvent { Code = hid, Up = up, DelayMs = Delay() });
    }

    void Add(MacroEvent e)
    {
        if (Result.Events.Count >= Protocol.MaxMacroEvents) return;
        Result.Events.Add(e);
        Refill();
    }

    void Refill()
    {
        list.Items.Clear();
        foreach (var e in Result.Events)
        {
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            var action = new TextBlock { Text = e.Up ? "release" : "press" };
            var ms = new TextBlock { Text = $"{e.DelayMs} ms", HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(action, 1); Grid.SetColumn(ms, 2);
            g.Children.Add(new TextBlock { Text = Protocol.CodeName(e.Code) }); g.Children.Add(action); g.Children.Add(ms);
            list.Items.Add(g);
        }
        if (list.Items.Count > 0) list.ScrollIntoView(list.Items[^1]);
        count.Text = $"{Result.Events.Count} of {Protocol.MaxMacroEvents} events";
        count.Style = (Style)Application.Current.Resources["CardDesc"];
    }
}

// Pick a library macro for a button; Secondary = create a new one.
sealed class MacroPickDialog : ContentDialog
{
    readonly ComboBox box = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "No macros yet" };
    public int Picked => box.SelectedIndex;

    public MacroPickDialog(IList<string> names, string? current)
    {
        Title = "Assign macro";
        PrimaryButtonText = "Assign"; SecondaryButtonText = "New macro…"; CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        foreach (var n in names) box.Items.Add(n);
        box.SelectedIndex = current is null ? (names.Count > 0 ? 0 : -1) : names.IndexOf(current);
        IsPrimaryButtonEnabled = box.SelectedIndex >= 0;
        box.SelectionChanged += (_, _) => IsPrimaryButtonEnabled = box.SelectedIndex >= 0;
        var root = new StackPanel { Spacing = 8, MinWidth = 360 };
        root.Children.Add(box);
        root.Children.Add(new TextBlock { Text = "Macros are managed in the Macros section.", Style = (Style)Application.Current.Resources["CardDesc"] });
        Content = root;
    }
}

static class Ask
{
    public static async Task<string?> Name(XamlRoot root, string title, string initial)
    {
        var box = new TextBox { Text = initial, MinWidth = 320 };
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        var d = new ContentDialog { XamlRoot = root, Title = title, Content = box, PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        return await d.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }

    public static async Task<bool> Confirm(XamlRoot root, string title, string text, string action)
    {
        var d = new ContentDialog { XamlRoot = root, Title = title, Content = text, PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        return await d.ShowAsync() == ContentDialogResult.Primary;
    }
}

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace X3Tool;

public sealed partial class MainWindow : Window
{
    static readonly string[] ButtonNames = ["Left", "Right", "Middle", "Side (back)", "Side (front)"];

    readonly Store store = Store.Load();
    Settings s;
    MouseDevice? dev;
    Applier? applier;
    bool loading, resetPending, busy;

    readonly ComboBox[] btnAction = new ComboBox[5];
    readonly Button[] btnEdit = new Button[5];
    readonly TextBlock[] btnDesc = new TextBlock[5];
    readonly NumberBox[] dpi = new NumberBox[6];
    readonly RadioButton[] stage = new RadioButton[6];
    readonly DispatcherQueueTimer rescan;

    public MainWindow()
    {
        InitializeComponent();
        s = store.Settings.Clone();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1180 * scale), (int)(900 * scale)));

        for (int i = 0; i < 5; i++)
        {
            int ui = i;
            btnAction[i] = new ComboBox { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
            foreach (var a in Protocol.Actions) btnAction[i].Items.Add(a.Name);
            btnEdit[i] = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(btnEdit[i], "Edit");
            btnAction[i].SelectionChanged += (_, _) => OnActionPicked(ui);
            btnEdit[i].Click += async (_, _) => await EditButtonDetail(ui);
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            right.Children.Add(btnEdit[i]); right.Children.Add(btnAction[i]);
            ButtonsPanel.Children.Add(Card($"Button {i + 1}", ButtonNames[i], right, out btnDesc[i]));
        }

        for (int i = 0; i < 6; i++)
        {
            stage[i] = new RadioButton { Content = $"Stage {i + 1}", GroupName = "stage", VerticalAlignment = VerticalAlignment.Center };
            dpi[i] = new NumberBox
            {
                Minimum = 50, Maximum = 26000, SmallChange = 50, LargeChange = 500, MinWidth = 160,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, VerticalAlignment = VerticalAlignment.Center,
            };
            stage[i].Checked += (_, _) => Changed();
            dpi[i].ValueChanged += NumberChanged;
            var g = CardGrid();
            g.Children.Add(stage[i]);
            Grid.SetColumn(dpi[i], 1); g.Children.Add(dpi[i]);
            DpiPanel.Children.Add(g);
        }
        DpiPanel.Children.Add(new TextBlock { Text = "The selected stage is active after Apply. Step 50, range 50–26000.", Style = (Style)Application.Current.Resources["CardDesc"], Margin = new Thickness(1, 4, 0, 0) });

        foreach (var n in Protocol.PollNames) Poll.Items.Add(n);
        Lod.Items.Add("1 mm"); Lod.Items.Add("2 mm");
        Poll.SelectionChanged += (_, _) => Changed();
        Lod.SelectionChanged += (_, _) => Changed();
        foreach (var t in new[] { Ripple, Angle, Motion }) t.Toggled += (_, _) => Changed();
        Debounce.ValueChanged += NumberChanged;
        DeepSleep.ValueChanged += NumberChanged;
        LightOff.ValueChanged += (_, _) => Changed();
        Apply.Click += async (_, _) => await ApplyAsync();
        Revert.Click += (_, _) => { s = store.Settings.Clone(); resetPending = false; LoadUi(); };
        FactoryReset.Click += async (_, _) =>
        {
            var d = new ContentDialog
            {
                XamlRoot = Content.XamlRoot, Title = "Restore factory settings?",
                Content = "All buttons, DPI stages, performance and power settings go back to defaults. Nothing is sent until you click Apply.",
                PrimaryButtonText = "Reset", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
            };
            if (await d.ShowAsync() != ContentDialogResult.Primary) return;
            s = new Settings(); resetPending = true; LoadUi();
        };
        MouseCpl.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:mousetouchpad") { UseShellExecute = true });

        // shortcut: polls for the mouse every 2 s only while none is open; a WM_DEVICECHANGE hook would be instant
        rescan = DispatcherQueue.CreateTimer();
        rescan.Interval = TimeSpan.FromSeconds(2);
        rescan.Tick += (_, _) => { if (dev is null && !busy) Connect(); };
        rescan.Start();
        Closed += (_, _) => { rescan.Stop(); dev?.Dispose(); };

        LoadUi();
        Connect();
    }

    void Columns_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool wide = e.NewSize.Width >= 860;
        Grid.SetColumn(RightCol, wide ? 1 : 0);
        Grid.SetRow(RightCol, wide ? 0 : 1);
        Columns.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Columns.ColumnSpacing = wide ? 24 : 0;
    }

    // ---------- state <-> UI ----------

    void LoadUi()
    {
        loading = true;
        for (int i = 0; i < 5; i++)
        {
            var b = s.Buttons[Protocol.UiSlots[i]];
            int idx = Array.FindIndex(Protocol.Actions, a => a.Id == b.Action);
            btnAction[i].SelectedIndex = idx < 0 ? Array.FindIndex(Protocol.Actions, a => a.Id == 0) : idx;
        }
        for (int i = 0; i < 6; i++)
        {
            dpi[i].Value = Math.Clamp(s.Dpi[i] / 50 * 50, 50, 26000);
            stage[i].IsChecked = s.ActiveStage == i;
        }
        Poll.SelectedIndex = Math.Clamp(s.PollIndex, 0, 3);
        Lod.SelectedIndex = Math.Clamp(s.LiftOff, 0, 1);
        Ripple.IsOn = s.Ripple; Angle.IsOn = s.AngleSnap; Motion.IsOn = s.MotionSync;
        Debounce.Value = Math.Clamp(s.DebounceMs, 2, 25);
        DeepSleep.Value = Math.Clamp(s.DeepSleepMin, 1, 60);
        LightOff.Value = Math.Clamp(s.LightOff, 1, 60);
        loading = false;
        Changed();
    }

    void NumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (double.IsNaN(e.NewValue)) { sender.Value = double.IsNaN(e.OldValue) ? sender.Minimum : e.OldValue; return; } // emptied box
        double v = Math.Round(e.NewValue / sender.SmallChange) * sender.SmallChange;
        if (v != e.NewValue) { sender.Value = Math.Clamp(v, sender.Minimum, sender.Maximum); return; }
        Changed();
    }

    void Changed()
    {
        if (loading) return;
        for (int i = 0; i < 6; i++)
        {
            s.Dpi[i] = (int)dpi[i].Value;
            if (stage[i].IsChecked == true) s.ActiveStage = i;
        }
        s.PollIndex = Poll.SelectedIndex; s.LiftOff = Lod.SelectedIndex;
        s.Ripple = Ripple.IsOn; s.AngleSnap = Angle.IsOn; s.MotionSync = Motion.IsOn;
        s.DebounceMs = (int)Debounce.Value; s.DeepSleepMin = (int)DeepSleep.Value; s.LightOff = (int)LightOff.Value;
        LightOffText.Text = $"Lights off after {s.LightOff * 0.5:0.#} min idle";
        for (int i = 0; i < 5; i++)
        {
            var b = s.Buttons[Protocol.UiSlots[i]];
            btnEdit[i].Visibility = b.Action is Protocol.ActShortcut or Protocol.ActMacro ? Visibility.Visible : Visibility.Collapsed;
            btnDesc[i].Text = ButtonNames[i] + b.Action switch
            {
                Protocol.ActShortcut => b.Key == 0 ? " · no key set" : $" · {Protocol.ModifierText(b.Modifiers)}{Protocol.CodeName(b.Key)}",
                Protocol.ActMacro => $" · macro, {b.Macro.Events.Count} events",
                _ => "",
            };
        }
        int n = Applier.Pending(s, store).Count + (resetPending ? 1 : 0);
        if (!busy) PendingText.Text = n == 0 ? "No changes" : $"{n} change{(n == 1 ? "" : "s")} pending";
        Apply.IsEnabled = n > 0 && dev is not null && !busy;
        Revert.IsEnabled = !busy;
    }

    void OnActionPicked(int ui)
    {
        if (loading || btnAction[ui].SelectedIndex < 0) return;
        var b = s.Buttons[Protocol.UiSlots[ui]];
        int id = Protocol.Actions[btnAction[ui].SelectedIndex].Id;
        if (id == b.Action) return;
        b.Action = id;
        Changed();
        if (id is Protocol.ActShortcut or Protocol.ActMacro) _ = EditButtonDetail(ui);
    }

    async Task EditButtonDetail(int ui)
    {
        var b = s.Buttons[Protocol.UiSlots[ui]];
        if (b.Action == Protocol.ActShortcut)
        {
            var d = new ShortcutDialog(b.Modifiers, b.Key) { XamlRoot = Content.XamlRoot };
            if (await d.ShowAsync() == ContentDialogResult.Primary) { b.Modifiers = d.Modifiers; b.Key = d.Key; }
        }
        else if (b.Action == Protocol.ActMacro)
        {
            var d = new MacroDialog(b.Macro) { XamlRoot = Content.XamlRoot };
            if (await d.ShowAsync() == ContentDialogResult.Primary) b.Macro = d.Result;
        }
        Changed();
    }

    // ---------- device ----------

    void Connect()
    {
        dev?.Dispose();
        dev = MouseDevice.Open();
        applier = dev is null ? null : new Applier(dev);
        if (dev is not null)
        {
            var d = dev;
            d.Event += (code, value) => { applier?.OnDeviceEvent(code, value); DispatcherQueue.TryEnqueue(() => OnDeviceEvent(d, code, value)); };
            d.Lost += () => DispatcherQueue.TryEnqueue(() => { if (d == dev) { dev.Dispose(); dev = null; applier = null; ShowDevice(); Changed(); } });
        }
        ShowDevice();
        Changed();
    }

    void ShowDevice(int battery = 0, bool asleep = false)
    {
        DeviceTitle.Text = dev is null ? "Mouse not found" : "Attack Shark X3";
        DeviceDesc.Text = dev is null ? "Plug in the cable or the 2.4 GHz dongle"
            : (dev.Wireless ? "Connected · 2.4 GHz" : "Connected · wired") + (asleep ? " · asleep, move the mouse to wake it" : "");
        BatteryPanel.Visibility = battery is > 0 and <= 10 ? Visibility.Visible : Visibility.Collapsed;
        BatteryIcon.Glyph = battery >= 10 ? "" : ((char)(0xE850 + battery)).ToString();
        BatteryText.Text = $"{battery * 10}%";
    }

    void OnDeviceEvent(MouseDevice d, int code, int value)
    {
        if (d != dev) return;
        switch (code)
        {
            case 0x1000 when value is >= 1 and <= 6 && !busy: // DPI button pressed on the mouse
                bool clean = !Applier.Pending(s, store).Any(p => p.Key == "dpi");
                s.ActiveStage = value - 1;
                if (clean) { store.Sent["dpi"] = Protocol.Dpi(s); store.Settings.ActiveStage = s.ActiveStage; store.Save(); }
                LoadUi();
                break;
            case 0x4010: // low byte 0 = asleep, high byte = battery in tens of percent
                ShowDevice(value >> 8 & 0xFF, (value & 0xFF) == 0);
                break;
        }
    }

    async Task ApplyAsync()
    {
        if (dev is null || applier is null) return;
        busy = true; Busy.IsActive = true; Info.IsOpen = false; Changed();
        var snapshot = s.Clone();
        bool doReset = resetPending;
        var a = applier;
        bool wireless = dev.Wireless;
        var failed = await Task.Run(() => a.Apply(snapshot, store, doReset, msg => DispatcherQueue.TryEnqueue(() => PendingText.Text = msg)));
        if (!failed.Contains("reset")) resetPending = false;
        busy = false; Busy.IsActive = false;
        Changed();
        Info.Severity = failed.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        Info.Title = failed.Count == 0 ? "Saved to the mouse" : "The mouse did not accept: " + string.Join(", ", failed);
        Info.Message = failed.Count > 0 && wireless ? "If it is asleep, move it and click Apply again." : "";
        Info.IsOpen = true;
    }

    // ---------- card helpers ----------

    static Grid CardGrid()
    {
        var g = new Grid { Style = (Style)Application.Current.Resources["Card"] };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return g;
    }

    static Grid Card(string header, string desc, FrameworkElement right, out TextBlock descText)
    {
        var g = CardGrid();
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = header });
        text.Children.Add(descText = new TextBlock { Text = desc, Style = (Style)Application.Current.Resources["CardDesc"] });
        g.Children.Add(text);
        Grid.SetColumn(right, 1); g.Children.Add(right);
        return g;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
}

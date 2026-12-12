using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
    bool loading, resetPending, busy, quitting;
    int lastBattery;
    Tray? tray;

    readonly ComboBox[] btnAction = new ComboBox[5];
    readonly Button[] btnEdit = new Button[5];
    readonly TextBlock[] btnDesc = new TextBlock[5];
    readonly NumberBox[] dpi = new NumberBox[6];
    readonly RadioButton[] stage = new RadioButton[6];
    readonly DispatcherQueueTimer rescan;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = "v" + typeof(App).Assembly.GetName().Version!.ToString(3);
        s = store.Current.Settings; // edits go straight into the selected profile
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "assets", "icon.ico")); // taskbar + Alt-Tab
        AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1180 * scale), (int)(900 * scale)));

        for (int i = 0; i < 5; i++)
        {
            int ui = i;
            btnAction[i] = new ComboBox { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
            foreach (var a in Protocol.Actions) btnAction[i].Items.Add(a.Name);
            btnEdit[i] = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(btnEdit[i], "Edit"); AutomationProperties.SetName(btnEdit[i], $"Edit button {i + 1}");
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
        Revert.Click += (_, _) => { store.Current.Settings = s = store.Settings.Clone(); resetPending = false; LoadUi(); }; // back to what the mouse has
        FactoryReset.Click += async (_, _) =>
        {
            var d = new ContentDialog
            {
                XamlRoot = Content.XamlRoot, Title = "Restore factory settings?",
                Content = "All buttons, DPI stages, performance and power settings go back to defaults. Nothing is sent until you click Apply.",
                PrimaryButtonText = "Reset", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
            };
            if (await d.ShowAsync() != ContentDialogResult.Primary) return;
            store.Current.Settings = s = new Settings(); resetPending = true; LoadUi();
        };
        MouseCpl.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:mousetouchpad") { UseShellExecute = true });

        // shortcut: polls for the mouse every 2 s only while none is open; a WM_DEVICECHANGE hook would be instant
        rescan = DispatcherQueue.CreateTimer();
        rescan.Interval = TimeSpan.FromSeconds(2);
        rescan.Tick += (_, _) => { if (dev is null && !busy) Connect(); };
        rescan.Start();
        Closed += (_, _) => { rescan.Stop(); tray?.Dispose(); dev?.Dispose(); store.Save(); };
        InitProfilesAndMacros();
        InitTray();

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
                Protocol.ActMacro => b.MacroName is { } mn ? $" · macro “{mn}”" : $" · macro, {b.Macro.Events.Count} events",
                _ => "",
            };
        }
        int n = Applier.Pending(s, store).Count + (resetPending ? 1 : 0);
        if (!busy) PendingText.Text = n == 0 ? "No changes" : $"{n} change{(n == 1 ? "" : "s")} pending";
        Apply.IsEnabled = n > 0 && dev is not null && !busy;
        Revert.IsEnabled = !busy;
        UpdateTray();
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
            var pick = new MacroPickDialog(store.Macros.Select(m => m.Name).ToList(), b.MacroName) { XamlRoot = Content.XamlRoot };
            var r = await pick.ShowAsync();
            var nm = r == ContentDialogResult.Primary ? store.Macros[pick.Picked]
                : r == ContentDialogResult.Secondary ? await CreateMacro() : null;
            if (nm is not null) { b.MacroName = nm.Name; b.Macro = nm.Macro.Clone(); store.Save(); }
        }
        Changed();
    }

    // ---------- tray ----------

    void InitTray()
    {
        tray = new Tray(WinRT.Interop.WindowNative.GetWindowHandle(this), Path.Combine(AppContext.BaseDirectory, "assets", "icon.ico"), TrayMenu, ShowFromTray);
        StayInTray.IsOn = tray.Visible = store.StayInTray;
        StayInTray.Toggled += (_, _) => { store.StayInTray = tray.Visible = StayInTray.IsOn; store.Save(); };
        AppWindow.Closing += (_, e) =>
        {
            if (!store.StayInTray || quitting) return;
            e.Cancel = true;
            AppWindow.Hide();
        };
        UpdateTray();
    }

    void ShowFromTray() { AppWindow.Show(); Activate(); }

    void UpdateTray()
    {
        if (tray is null) return;
        var m = store.Settings; // what the mouse has, not unsent edits
        string battery = dev is not null && lastBattery is > 0 and <= 10 ? $"{lastBattery * 10}" : "--";
        string name = store.Current.Name.Length > 40 ? store.Current.Name[..39] + "…" : store.Current.Name;
        tray.Tip = $"Battery: {battery}% DPI: {m.Dpi[Math.Clamp(m.ActiveStage, 0, 5)]}\nProfile: {name}";
    }

    IReadOnlyList<Tray.Item> TrayMenu()
    {
        var m = store.Settings;
        bool canSend = applier is not null && !busy;
        var items = new List<Tray.Item> { new("DPI", Header: true) };
        for (int i = 0; i < 6; i++)
        {
            int stage = i;
            items.Add(new($"{m.Dpi[i]}", Checked: m.ActiveStage == i, Enabled: canSend, Click: () => _ = TraySetStage(stage)));
        }
        items.Add(new("-"));
        items.Add(new("Profile", Header: true));
        for (int i = 0; i < store.Profiles.Count; i++)
        {
            int p = i;
            string n = store.Profiles[i].Name;
            items.Add(new(n.Length > 40 ? n[..39] + "…" : n, Checked: i == store.ActiveProfile, Enabled: canSend, Click: () => _ = TraySelectProfile(p)));
        }
        items.Add(new("-"));
        items.Add(new("Open X3 Mouse Tool", Click: ShowFromTray));
        items.Add(new("Quit", Click: () => { quitting = true; Close(); }));
        return items;
    }

    // Tray picks take effect at once (no Apply): DPI sends only the stage switch.
    async Task TraySetStage(int stage)
    {
        if (applier is not { } a || busy) return;
        var m = store.Settings.Clone();
        m.ActiveStage = stage;
        var packet = Protocol.Dpi(m);
        busy = true; Changed();
        bool ok = await Task.Run(() => a.SendSection("dpi", packet, store));
        busy = false;
        if (ok) { store.Settings.ActiveStage = s.ActiveStage = stage; store.Save(); LoadUi(); }
        else Changed();
    }

    async Task TraySelectProfile(int i)
    {
        if (busy) return;
        if (i != store.ActiveProfile) SelectProfile(i);
        await ApplyAsync();
    }

    // ---------- profiles ----------

    void InitProfilesAndMacros()
    {
        RefillProfiles();
        RefillMacros();
        ProfileBox.SelectionChanged += (_, _) =>
        {
            if (loading || ProfileBox.SelectedIndex < 0 || ProfileBox.SelectedIndex == store.ActiveProfile) return;
            store.ActiveProfile = ProfileBox.SelectedIndex;
            s = store.Current.Settings; resetPending = false;
            store.Save(); LoadUi();
        };
        NewProfile.Click += async (_, _) =>
        {
            if (await Ask.Name(Content.XamlRoot, "New profile", $"Profile {store.Profiles.Count + 1}") is not { } name) return;
            store.Profiles.Add(new Profile { Name = Store.Unique(name, store.Profiles.Select(p => p.Name)), Settings = s.Clone() });
            SelectProfile(store.Profiles.Count - 1);
        };
        RenameProfile.Click += async (_, _) =>
        {
            if (await Ask.Name(Content.XamlRoot, "Rename profile", store.Current.Name) is not { } name) return;
            store.Current.Name = Store.Unique(name, store.Profiles.Where(p => p != store.Current).Select(p => p.Name));
            SelectProfile(store.ActiveProfile);
        };
        DeleteProfile.Click += async (_, _) =>
        {
            if (!await Ask.Confirm(Content.XamlRoot, $"Delete \"{store.Current.Name}\"?", "The profile is removed from this PC. The mouse keeps its current settings.", "Delete")) return;
            store.Profiles.RemoveAt(store.ActiveProfile);
            if (store.Profiles.Count == 0) store.Profiles.Add(new Profile { Settings = store.Settings.Clone() });
            SelectProfile(Math.Min(store.ActiveProfile, store.Profiles.Count - 1));
        };
        ExportProfile.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = store.Current.Name };
            picker.FileTypeChoices.Add("X3 profile", [".json"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSaveFileAsync() is not { } file) return;
            await File.WriteAllTextAsync(file.Path, System.Text.Json.JsonSerializer.Serialize(store.Current, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            ShowInfo(InfoBarSeverity.Success, $"Exported \"{store.Current.Name}\"", "");
        };
        ImportProfile.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSingleFileAsync() is not { } file) return;
            Profile? p = null;
            try { p = System.Text.Json.JsonSerializer.Deserialize<Profile>(await File.ReadAllTextAsync(file.Path)); }
            catch (Exception e) when (e is System.Text.Json.JsonException or IOException or UnauthorizedAccessException) { }
            if (p is not { Valid: true }) { ShowInfo(InfoBarSeverity.Error, "Not an X3 profile", file.Name); return; }
            p.Name = Store.Unique(p.Name, store.Profiles.Select(x => x.Name));
            store.Profiles.Add(p);
            SelectProfile(store.Profiles.Count - 1);
        };
        NewMacro.Click += async (_, _) => await CreateMacro();
    }

    void SelectProfile(int i)
    {
        store.ActiveProfile = i;
        s = store.Current.Settings; resetPending = false;
        store.Save();
        RefillProfiles();
        LoadUi();
    }

    void RefillProfiles()
    {
        loading = true;
        ProfileBox.Items.Clear();
        foreach (var p in store.Profiles) ProfileBox.Items.Add(p.Name);
        ProfileBox.SelectedIndex = store.ActiveProfile;
        DeleteProfile.IsEnabled = store.Profiles.Count > 1;
        loading = false;
    }

    // ---------- macro library ----------

    async Task<NamedMacro?> CreateMacro()
    {
        var d = new MacroDialog(new Macro(), $"Macro {store.Macros.Count + 1}") { XamlRoot = Content.XamlRoot, Title = "New macro" };
        if (await d.ShowAsync() != ContentDialogResult.Primary) return null;
        var nm = new NamedMacro { Name = Store.Unique(d.MacroName!, store.Macros.Select(m => m.Name)), Macro = d.Result };
        store.Macros.Add(nm);
        store.Save();
        RefillMacros();
        return nm;
    }

    // Every button in every profile assigned from this macro, by name.
    IEnumerable<ButtonSlot> Users(string name) =>
        store.Profiles.SelectMany(p => p.Settings.Buttons).Where(b => b.MacroName == name);

    async Task EditMacro(NamedMacro nm)
    {
        var d = new MacroDialog(nm.Macro, nm.Name) { XamlRoot = Content.XamlRoot };
        if (await d.ShowAsync() != ContentDialogResult.Primary) return;
        string name = Store.Unique(d.MacroName!, store.Macros.Where(m => m != nm).Select(m => m.Name));
        foreach (var b in Users(nm.Name).ToList()) { b.MacroName = name; b.Macro = d.Result.Clone(); }
        nm.Name = name; nm.Macro = d.Result;
        store.Save();
        RefillMacros();
        Changed();
    }

    async Task DeleteMacro(NamedMacro nm)
    {
        if (!await Ask.Confirm(Content.XamlRoot, $"Delete \"{nm.Name}\"?", "Buttons using it keep their current copy until you assign something else.", "Delete")) return;
        foreach (var b in Users(nm.Name)) b.MacroName = null;
        store.Macros.Remove(nm);
        store.Save();
        RefillMacros();
        Changed();
    }

    void RefillMacros()
    {
        MacrosPanel.Children.Clear();
        if (store.Macros.Count == 0)
            MacrosPanel.Children.Add(new TextBlock { Text = "No macros yet. Create one here, then set a button to Macro.", Style = (Style)Application.Current.Resources["CardDesc"] });
        string[] modes = ["plays the set number of times", "plays until a key is pressed", "plays while held"];
        foreach (var nm in store.Macros)
        {
            var edit = new Button { Content = new FontIcon { Glyph = "\uE70F", FontSize = 14 } };
            var del = new Button { Content = new FontIcon { Glyph = "\uE74D", FontSize = 14 } };
            ToolTipService.SetToolTip(edit, "Edit"); ToolTipService.SetToolTip(del, "Delete");
            AutomationProperties.SetName(edit, $"Edit {nm.Name}"); AutomationProperties.SetName(del, $"Delete {nm.Name}");
            edit.Click += async (_, _) => await EditMacro(nm);
            del.Click += async (_, _) => await DeleteMacro(nm);
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(edit); right.Children.Add(del);
            MacrosPanel.Children.Add(Card(nm.Name, $"{nm.Macro.Events.Count} events · {modes[Math.Clamp(nm.Macro.Mode, 0, 2)]}", right, out _));
        }
    }

    void ShowInfo(InfoBarSeverity sev, string title, string message)
    {
        Info.Severity = sev; Info.Title = title; Info.Message = message; Info.IsOpen = true;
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
        lastBattery = battery;
        DeviceTitle.Text = dev is null ? "Mouse not found" : "Attack Shark X3";
        DeviceDesc.Text = dev is null ? "Plug in the cable or the 2.4 GHz dongle"
            : (dev.Wireless ? "Connected · 2.4 GHz" : "Connected · wired") + (asleep ? " · asleep, move the mouse to wake it" : "");
        BatteryPanel.Visibility = battery is > 0 and <= 10 ? Visibility.Visible : Visibility.Collapsed;
        BatteryIcon.Glyph = battery >= 10 ? "" : ((char)(0xE850 + battery)).ToString();
        BatteryText.Text = $"{battery * 10}%";
        UpdateTray();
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
        if (dev is null || applier is null || busy) return;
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

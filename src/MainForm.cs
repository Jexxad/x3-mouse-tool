namespace X3Tool;

sealed class MainForm : Form
{
    static readonly Color Bg = Color.FromArgb(24, 24, 24), Panel = Color.FromArgb(34, 34, 34),
        Fg = Color.FromArgb(230, 230, 230), Accent = Color.FromArgb(226, 33, 28), Dim = Color.FromArgb(150, 150, 150);

    readonly Store store = Store.Load();
    Settings s;
    MouseDevice? dev;
    Applier? applier;
    bool loading, resetPending, busy;

    readonly ComboBox[] btnAction = new ComboBox[5];
    readonly Button[] btnEdit = new Button[5];
    readonly NumericUpDown[] dpi = new NumericUpDown[6];
    readonly RadioButton[] stage = new RadioButton[6];
    readonly ComboBox poll = Combo(Protocol.PollNames), lod = Combo(["1 mm", "2 mm"]);
    readonly CheckBox ripple = Check("Ripple control"), angle = Check("Angle snap"), motion = Check("Motion sync");
    readonly NumericUpDown debounce = Num(2, 25, 1), deepSleep = Num(1, 60, 1);
    readonly TrackBar lightOff = new() { Minimum = 1, Maximum = 60, TickStyle = TickStyle.None, Width = 150, AutoSize = false, Height = 26 };
    readonly Label lightOffText = Lbl(""), status = Lbl("Searching…"), pendingText = Lbl("");
    readonly Button apply = Btn("Apply"), revert = Btn("Revert"), reset = Btn("Factory reset…");
    readonly System.Windows.Forms.Timer rescan = new() { Interval = 800 };

    public MainForm()
    {
        s = store.Settings.Clone();
        Text = "X3 Mouse Tool";
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Bg; ForeColor = Fg;
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        StartPosition = FormStartPosition.CenterScreen;

        var root = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(10) };
        Controls.Add(root);

        // Buttons
        var buttons = Table(3);
        string[] names = ["1  Left", "2  Right", "3  Middle", "4  Side (back)", "5  Side (front)"];
        for (int i = 0; i < 5; i++)
        {
            int ui = i;
            btnAction[i] = Combo(Protocol.Actions.Select(a => a.Name).ToArray());
            btnAction[i].Width = 170;
            btnEdit[i] = Btn("…"); btnEdit[i].Width = 34;
            btnAction[i].SelectedIndexChanged += (_, _) => OnActionPicked(ui);
            btnEdit[i].Click += (_, _) => EditButtonDetail(ui);
            buttons.Controls.AddRange([Lbl(names[i]), btnAction[i], btnEdit[i]]);
        }

        // DPI
        var dpiBox = Table(2);
        for (int i = 0; i < 6; i++)
        {
            stage[i] = new RadioButton { Text = $"Stage {i + 1}", AutoSize = true, ForeColor = Fg, Margin = new Padding(3, 6, 3, 3) };
            dpi[i] = Num(50, 26000, 50); dpi[i].Width = 90;
            stage[i].CheckedChanged += (_, _) => Changed();
            dpi[i].ValueChanged += (_, _) => Changed();
            dpiBox.Controls.AddRange([stage[i], dpi[i]]);
        }

        var perf = Table(2);
        perf.Controls.AddRange([Lbl("Polling rate"), poll, Lbl("Lift-off distance"), lod, Lbl("Key response (ms)"), debounce]);
        var toggles = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown };
        toggles.Controls.AddRange([ripple, angle, motion]);
        perf.Controls.Add(toggles); perf.SetColumnSpan(toggles, 2);

        var power = Table(2);
        var lightRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        lightRow.Controls.AddRange([lightOff, lightOffText]);
        power.Controls.AddRange([Lbl("Sleep time"), lightRow, Lbl("Deep sleep (min)"), deepSleep]);

        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        left.Controls.AddRange([Group("Buttons", buttons), Group("Power", power)]);
        var right = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        right.Controls.AddRange([Group("DPI (active stage = selected)", dpiBox), Group("Performance", perf)]);
        root.Controls.Add(left); root.Controls.Add(right);

        var bar = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(3, 8, 3, 3) };
        var mouseCpl = Btn("Windows mouse settings");
        mouseCpl.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("main.cpl") { UseShellExecute = true });
        apply.BackColor = Accent;
        bar.Controls.AddRange([apply, revert, reset, mouseCpl, pendingText]);
        root.Controls.Add(bar); root.SetColumnSpan(bar, 2);
        status.ForeColor = Dim;
        root.Controls.Add(status); root.SetColumnSpan(status, 2);

        foreach (var c in new Control[] { poll, lod }) ((ComboBox)c).SelectedIndexChanged += (_, _) => Changed();
        foreach (var c in new[] { ripple, angle, motion }) c.CheckedChanged += (_, _) => Changed();
        foreach (var n in new[] { debounce, deepSleep }) n.ValueChanged += (_, _) => Changed();
        lightOff.ValueChanged += (_, _) => Changed();
        apply.Click += async (_, _) => await ApplyAsync();
        revert.Click += (_, _) => { s = store.Settings.Clone(); resetPending = false; LoadUi(); };
        reset.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Restore factory settings on the mouse? Sent when you click Apply.", Text,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            s = new Settings(); resetPending = true; LoadUi();
        };
        rescan.Tick += (_, _) => { rescan.Stop(); Connect(); };

        LoadUi();
        Load += (_, _) => Connect(); // needs a window handle for BeginInvoke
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
            stage[i].Checked = s.ActiveStage == i;
        }
        poll.SelectedIndex = Math.Clamp(s.PollIndex, 0, 3);
        lod.SelectedIndex = Math.Clamp(s.LiftOff, 0, 1);
        ripple.Checked = s.Ripple; angle.Checked = s.AngleSnap; motion.Checked = s.MotionSync;
        debounce.Value = Math.Clamp(s.DebounceMs, 2, 25);
        deepSleep.Value = Math.Clamp(s.DeepSleepMin, 1, 60);
        lightOff.Value = Math.Clamp(s.LightOff, 1, 60);
        loading = false;
        Changed();
    }

    void Changed()
    {
        if (loading) return;
        for (int i = 0; i < 6; i++)
        {
            s.Dpi[i] = (int)dpi[i].Value;
            if (stage[i].Checked) s.ActiveStage = i;
        }
        s.PollIndex = poll.SelectedIndex; s.LiftOff = lod.SelectedIndex;
        s.Ripple = ripple.Checked; s.AngleSnap = angle.Checked; s.MotionSync = motion.Checked;
        s.DebounceMs = (int)debounce.Value; s.DeepSleepMin = (int)deepSleep.Value; s.LightOff = lightOff.Value;
        lightOffText.Text = $"{lightOff.Value * 0.5:0.0} min";
        for (int i = 0; i < 5; i++)
        {
            int act = s.Buttons[Protocol.UiSlots[i]].Action;
            btnEdit[i].Enabled = act is Protocol.ActShortcut or Protocol.ActMacro;
        }
        int n = Applier.Pending(s, store).Count + (resetPending ? 1 : 0);
        pendingText.Text = n == 0 ? "No changes" : $"{n} change{(n == 1 ? "" : "s")} pending";
        apply.Enabled = n > 0 && dev is not null && !busy;
        revert.Enabled = !busy;
    }

    void OnActionPicked(int ui)
    {
        if (loading) return;
        var b = s.Buttons[Protocol.UiSlots[ui]];
        int id = Protocol.Actions[btnAction[ui].SelectedIndex].Id;
        if (id == b.Action) return;
        b.Action = id;
        if (id is Protocol.ActShortcut or Protocol.ActMacro) EditButtonDetail(ui);
        Changed();
    }

    void EditButtonDetail(int ui)
    {
        var b = s.Buttons[Protocol.UiSlots[ui]];
        if (b.Action == Protocol.ActShortcut)
        {
            using var d = new ShortcutDialog(b.Modifiers, b.Key);
            if (d.ShowDialog(this) == DialogResult.OK) { b.Modifiers = d.Modifiers; b.Key = d.Key; }
        }
        else if (b.Action == Protocol.ActMacro)
        {
            using var d = new MacroDialog(b.Macro);
            if (d.ShowDialog(this) == DialogResult.OK) b.Macro = d.Result;
        }
        Changed();
    }

    // ---------- device ----------

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0219 && !busy) { rescan.Stop(); rescan.Start(); } // WM_DEVICECHANGE
        base.WndProc(ref m);
    }

    void Connect()
    {
        dev?.Dispose();
        dev = MouseDevice.Open();
        applier = dev is null ? null : new Applier(dev);
        if (dev is not null)
        {
            var d = dev;
            d.Event += (code, value) => { applier?.OnDeviceEvent(code, value); BeginInvoke(() => OnDeviceEvent(d, code, value)); };
            d.Lost += () => BeginInvoke(() => { rescan.Stop(); rescan.Start(); });
        }
        status.Text = dev is null ? "Mouse not found — plug in the cable or the 2.4 GHz dongle"
            : dev.Wireless ? "Connected · 2.4 GHz" : "Connected · wired";
        Changed();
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
            case 0x4010: // status: low byte 0 = asleep, high byte = battery in tens of percent
                int battery = value >> 8 & 0xFF;
                status.Text = (d.Wireless ? "Connected · 2.4 GHz" : "Connected · wired") + (battery is > 0 and <= 10 ? $" · battery {battery * 10}%" : "")
                              + ((value & 0xFF) == 0 ? " · asleep (move the mouse to wake it)" : "");
                break;
        }
    }

    async Task ApplyAsync()
    {
        if (dev is null || applier is null) return;
        busy = true; Changed();
        var snapshot = s.Clone();
        bool doReset = resetPending;
        var a = applier;
        var failed = await Task.Run(() => a.Apply(snapshot, store, doReset, msg => BeginInvoke(() => pendingText.Text = msg)));
        if (!failed.Contains("reset")) resetPending = false;
        busy = false;
        Changed();
        if (failed.Count > 0)
            MessageBox.Show(this, "The mouse did not accept: " + string.Join(", ", failed) +
                (dev?.Wireless == true ? "\nIf it is asleep, move it and click Apply again." : ""), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { dev?.Dispose(); base.OnFormClosed(e); }

    // ---------- small UI helpers ----------

    static Label Lbl(string t) => new() { Text = t, AutoSize = true, ForeColor = Fg, Margin = new Padding(3, 7, 8, 3) };
    static CheckBox Check(string t) => new() { Text = t, AutoSize = true, ForeColor = Fg };
    static Button Btn(string t) => new()
    {
        Text = t, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Panel, ForeColor = Fg,
        FlatAppearance = { BorderColor = Color.FromArgb(70, 70, 70) }, Padding = new Padding(6, 2, 6, 2),
    };
    static ComboBox Combo(string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Panel, ForeColor = Fg, Width = 110 };
        c.Items.AddRange(items);
        return c;
    }
    static NumericUpDown Num(int min, int max, int step) => new()
    {
        Minimum = min, Maximum = max, Increment = step, Width = 70, BackColor = Panel, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle,
    };
    static TableLayoutPanel Table(int cols) => new() { ColumnCount = cols, AutoSize = true, Dock = DockStyle.Fill };
    static GroupBox Group(string title, Control content)
    {
        var g = new GroupBox { Text = title, ForeColor = Dim, AutoSize = true, Padding = new Padding(8), MinimumSize = new Size(330, 0) };
        g.Controls.Add(content);
        return g;
    }
}

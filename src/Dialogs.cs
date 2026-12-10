namespace X3Tool;

static class Theme
{
    public static void Apply(Form f)
    {
        f.BackColor = Color.FromArgb(24, 24, 24); f.ForeColor = Color.FromArgb(230, 230, 230);
        f.Font = new Font("Segoe UI", 9.5f);
        f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = f.MinimizeBox = false;
        f.StartPosition = FormStartPosition.CenterParent; f.ShowInTaskbar = false;
        f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
    }

    public static Button Btn(string t, DialogResult r = DialogResult.None) => new()
    {
        Text = t, AutoSize = true, DialogResult = r, FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(34, 34, 34), FlatAppearance = { BorderColor = Color.FromArgb(70, 70, 70) },
    };
}

// Press the key combination; modifiers come from the checkboxes or from what is held.
sealed class ShortcutDialog : Form
{
    public byte Modifiers { get; private set; }
    public byte Key { get; private set; }
    readonly CheckBox[] mods = new[] { "Ctrl", "Shift", "Alt", "Win" }.Select(t => new CheckBox { Text = t, AutoSize = true }).ToArray();
    readonly TextBox keyBox = new() { ReadOnly = true, Width = 150, BackColor = Color.FromArgb(34, 34, 34), ForeColor = Color.White };
    readonly Button ok = Theme.Btn("OK", DialogResult.OK);

    public ShortcutDialog(byte modifiers, byte key)
    {
        Theme.Apply(this);
        Text = "Assign shortcut";
        Modifiers = modifiers; Key = key;
        for (int i = 0; i < 4; i++) mods[i].Checked = (modifiers & (1 << i)) != 0;
        keyBox.Text = key == 0 ? "click here, press a key" : Protocol.CodeName(key);
        keyBox.KeyDown += (_, e) =>
        {
            e.SuppressKeyPress = true;
            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return;
            if (Protocol.HidFromKeys(e.KeyCode) is not { } hid) return;
            Key = hid; keyBox.Text = Protocol.CodeName(hid);
            mods[0].Checked |= e.Control; mods[1].Checked |= e.Shift; mods[2].Checked |= e.Alt;
            ok.Enabled = true;
        };
        ok.Enabled = key != 0;
        ok.Click += (_, _) => Modifiers = (byte)mods.Select((c, i) => c.Checked ? 1 << i : 0).Sum();
        var flow = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(10) };
        flow.Controls.AddRange(mods);
        flow.Controls.AddRange([keyBox, ok, Theme.Btn("Cancel", DialogResult.Cancel)]);
        Controls.Add(flow);
        AcceptButton = null; CancelButton = null;
    }
}

sealed class MacroDialog : Form
{
    public Macro Result { get; }
    readonly ListView list = new() { View = View.Details, FullRowSelect = true, Width = 360, Height = 260, HideSelection = false,
        BackColor = Color.FromArgb(34, 34, 34), ForeColor = Color.White };
    readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    readonly NumericUpDown loops = new() { Minimum = 1, Maximum = 255, Width = 60 };
    readonly NumericUpDown delay = new() { Minimum = 1, Maximum = 60000, Width = 80 };
    readonly ComboBox mouseBtn = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    readonly Button record = Theme.Btn("● Record keys");
    bool recording;
    readonly System.Diagnostics.Stopwatch clock = new();

    public MacroDialog(Macro m)
    {
        Theme.Apply(this);
        Text = "Macro";
        KeyPreview = true;
        Result = new Macro { Mode = m.Mode, Loops = m.Loops, Events = m.Events.Select(e => new MacroEvent { Code = e.Code, Up = e.Up, DelayMs = e.DelayMs }).ToList() };
        mode.Items.AddRange(["Play the number of times", "Play until any key is pressed", "Play while held"]);
        mode.SelectedIndex = Math.Clamp(m.Mode, 0, 2);
        loops.Value = Math.Clamp(m.Loops, 1, 255);
        mouseBtn.Items.AddRange(Protocol.MouseCodes.Select(c => c.Name).ToArray());
        mouseBtn.SelectedIndex = 0;
        list.Columns.Add("Key", 150); list.Columns.Add("Action", 80); list.Columns.Add("Delay after (ms)", 110);

        var addMouse = Theme.Btn("Add click");
        var setDelay = Theme.Btn("Set delay");
        var del = Theme.Btn("Delete");
        var clear = Theme.Btn("Clear");
        var ok = Theme.Btn("OK", DialogResult.OK);
        ok.Click += (_, _) => { Result.Mode = mode.SelectedIndex; Result.Loops = (int)loops.Value; };

        record.Click += (_, _) => { recording = !recording; record.Text = recording ? "■ Stop" : "● Record keys"; clock.Restart(); list.Focus(); };
        addMouse.Click += (_, _) =>
        {
            byte code = Protocol.MouseCodes[mouseBtn.SelectedIndex].Code;
            Add(new MacroEvent { Code = code, DelayMs = (int)delay.Value });
            Add(new MacroEvent { Code = code, Up = true, DelayMs = (int)delay.Value });
        };
        setDelay.Click += (_, _) => { foreach (int i in list.SelectedIndices) Result.Events[i].DelayMs = (int)delay.Value; Refill(); };
        del.Click += (_, _) => { foreach (int i in list.SelectedIndices.Cast<int>().OrderDescending()) Result.Events.RemoveAt(i); Refill(); };
        clear.Click += (_, _) => { Result.Events.Clear(); Refill(); };
        KeyDown += (_, e) => RecordKey(e, up: false);
        KeyUp += (_, e) => RecordKey(e, up: true);

        var side = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown };
        side.Controls.AddRange([record, new Label { Text = "Mouse button", AutoSize = true }, mouseBtn, addMouse,
            new Label { Text = "Delay (ms)", AutoSize = true }, delay, setDelay, del, clear]);
        var top = new FlowLayoutPanel { AutoSize = true };
        top.Controls.AddRange([mode, new Label { Text = "Times", AutoSize = true, Margin = new Padding(8, 7, 3, 3) }, loops]);
        var bottom = new FlowLayoutPanel { AutoSize = true };
        bottom.Controls.AddRange([ok, Theme.Btn("Cancel", DialogResult.Cancel),
            new Label { Text = $"max {Protocol.MaxMacroEvents} events", AutoSize = true, Margin = new Padding(8, 7, 3, 3) }]);
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(10) };
        grid.Controls.Add(top); grid.SetColumnSpan(top, 2);
        grid.Controls.Add(list); grid.Controls.Add(side);
        grid.Controls.Add(bottom); grid.SetColumnSpan(bottom, 2);
        Controls.Add(grid);
        Refill();
    }

    void RecordKey(KeyEventArgs e, bool up)
    {
        if (!recording) return;
        e.Handled = e.SuppressKeyPress = true;
        if (Protocol.HidFromKeys(e.KeyCode) is not { } hid) return;
        var last = Result.Events.LastOrDefault();
        if (!up && last is { Up: false } && last.Code == hid) return; // ignore key auto-repeat
        if (last is not null) last.DelayMs = Math.Max(1, (int)clock.ElapsedMilliseconds);
        clock.Restart();
        Add(new MacroEvent { Code = hid, Up = up, DelayMs = (int)delay.Value });
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        !recording && base.ProcessCmdKey(ref msg, keyData); // while recording, Tab/Enter/arrows are macro keys

    void Add(MacroEvent e)
    {
        if (Result.Events.Count >= Protocol.MaxMacroEvents) return;
        Result.Events.Add(e);
        Refill();
    }

    void Refill()
    {
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var e in Result.Events)
            list.Items.Add(new ListViewItem([Protocol.CodeName(e.Code), e.Up ? "release" : "press", e.DelayMs.ToString()]));
        list.EndUpdate();
    }
}

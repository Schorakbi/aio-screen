namespace AioScreen;

/// <summary>
/// The one settings window: live preview of the AIO on the left (editable boxes on the Custom layout),
/// Layout / Look / Behavior tabs on the right. Every change shows in the preview at once; Apply or OK
/// saves and sends it to the screen. Runs in the settings app's process, so it uses no memory once closed.
/// </summary>
internal sealed class SettingsForm : Form
{
    readonly AppSettings _s; // working copy: the preview follows it, Apply saves it
    readonly Action<AppSettings> _apply;
    readonly LayoutEditor _editor;
    bool _loading = true;

    readonly CheckedListBox _metrics = new() { CheckOnClick = true, IntegralHeight = false, Dock = DockStyle.Fill };
    readonly ComboBox _layout = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly NumericUpDown _refresh = new() { Minimum = 250, Maximum = 10000, Increment = 250, Width = 90 };
    readonly Button _accent = new() { Width = 90, FlatStyle = FlatStyle.Flat };
    readonly Button _bgColor = new() { Width = 90, FlatStyle = FlatStyle.Flat };
    readonly TextBox _bgPath = new() { Width = 220 };
    readonly TrackBar _dim = new() { Minimum = 0, Maximum = 90, TickFrequency = 10, Width = 220 };
    readonly CheckBox _fahrenheit = new() { Text = "Show temperatures in °F", AutoSize = true };
    readonly CheckBox _clock24 = new() { Text = "24-hour clock", AutoSize = true };
    readonly CheckBox _round = new() { Text = "Round screen (keep Focus and Grid inside the circle)", AutoSize = true };
    readonly CheckBox _smooth = new() { Text = "Smooth gauges (rings and bars glide to new values)", AutoSize = true };
    readonly CheckBox _gpu = new() { Text = "Draw Deep space with the graphics card (less CPU, ~55 MB more RAM)", AutoSize = true };
    readonly NumericUpDown _seconds = new() { Minimum = 2, Maximum = 120, Width = 55 };
    readonly ComboBox _transition = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    readonly ComboBox _soloStyle = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    readonly ComboBox _bgKind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    readonly ComboBox _fps = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    readonly CheckBox _pauseAnim = new() { Text = "While a fullscreen game is in front: freeze the animated background,\nvideos and GIFs, change pages without animation (values still update)", AutoSize = true };
    readonly TextBox _mediaPath = new() { Width = 230 };
    readonly ComboBox _overlay = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    readonly CheckBox _guard = new() { Text = "Lock the cursor out of the AIO screen", AutoSize = true };
    readonly CheckBox _pause = new() { Text = "Turn the cursor lock off while a fullscreen game is in front", AutoSize = true };
    readonly CheckBox _rescue = new() { Text = "Move windows that open on the AIO screen to the main screen", AutoSize = true };
    readonly CheckBox _startup = new() { Text = "Start with Windows (hidden, like MSI Center: not listed in Startup apps)", AutoSize = true };
    readonly CheckBox _trayIcon = new() { Text = "Show an icon in the notification area\n(double-click it to open this window)", AutoSize = true };
    readonly TrackBar _bright = new() { Minimum = AioHid.MinBrightness, Maximum = 100, TickFrequency = 10, Width = 200 };
    readonly Label _brightValue = new() { AutoSize = true, Margin = new Padding(4, 8, 0, 0) };
    readonly CheckBox _nightDim = new() { Text = "Dim at night, from", AutoSize = true };
    readonly DateTimePicker _nightFrom = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 70 };
    readonly DateTimePicker _nightTo = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 70 };
    readonly TrackBar _nightBright = new() { Minimum = AioHid.MinBrightness, Maximum = 100, TickFrequency = 10, Width = 200 };
    readonly Label _nightValue = new() { AutoSize = true, Margin = new Padding(4, 8, 0, 0) };
    readonly System.Windows.Forms.Timer _liveBrightness = new() { Interval = 150 };
    int _liveSent = -1;
    bool _liveChanged;
    readonly CheckBox _screenOn = new() { Text = "AIO screen on\n(off: it becomes a normal Windows screen; the cursor lock and the CPU temperature stop too)", AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
    readonly CheckBox _cpuTemp = new() { Text = "CPU temperature through PawnIO (Windows asks for admin once)", AutoSize = true };
    readonly CheckBox _closeStops = new() { Text = "Exit from the tray icon (or closing this window\nwhen there is no icon) also stops the screen", AutoSize = true };

    // Layout tab sections, shown or hidden depending on the chosen layout.
    Control _metricsBox = null!, _carouselRow = null!, _styleRow = null!, _mediaBox = null!;
    readonly FlowLayoutPanel _customHost = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
    readonly Label _hint = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 8, 0, 0) };

    public SettingsForm(AppSettings settings, Action<AppSettings> apply)
    {
        _s = settings;
        _apply = apply;

        Text = "AIO Screen";
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.None; // scaled by hand below, for this screen's DPI
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Icons.App();

        var tabs = new TabControl { Size = new Size(560, 660), Margin = new Padding(4, 8, 8, 4) };
        tabs.TabPages.Add(Page("Layout", BuildLayoutTab()));
        tabs.TabPages.Add(Page("Look", BuildLook()));
        tabs.TabPages.Add(Page("Behavior", BuildBehavior()));
        var buttons = BuildButtons();
        LoadValues();

        // Everything above is sized for 100%: grow it for 125%, 150%... (fonts already follow the DPI).
        // The preview and box editor are built afterwards, already in this screen's pixels.
        float k = DeviceDpi / 96f;
        if (k != 1)
        {
            tabs.Scale(new SizeF(k, k));
            buttons.Scale(new SizeF(k, k));
            _customHost.Scale(new SizeF(k, k));
        }

        _editor = new LayoutEditor(this, _s);
        _customHost.Controls.Add(_editor.BoxPanel);
        tabs.Height = Math.Max(tabs.Height, _editor.PreviewColumn.GetPreferredSize(Size.Empty).Height);

        var root = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding((int)(6 * k)) };
        root.Controls.Add(_editor.PreviewColumn, 0, 0);
        root.Controls.Add(tabs, 1, 0);
        root.Controls.Add(buttons, 0, 1);
        root.SetColumnSpan(buttons, 2);
        Controls.Add(root);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        WireChanges(tabs);
        _loading = false;
        UpdateSections();
        FormClosed += (_, _) => _editor.Dispose();
    }

    static TabPage Page(string title, Control content)
    {
        var page = new TabPage(title) { Padding = new Padding(8), AutoScroll = true, UseVisualStyleBackColor = true };
        page.Controls.Add(content);
        return page;
    }

    // ---- tabs -----------------------------------------------------------------------------------

    Control BuildLayoutTab()
    {
        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };

        var layoutRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        layoutRow.Controls.Add(new Label { Text = "Layout:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        // Same order as the ScreenLayout enum.
        _layout.Items.AddRange(new object[] { "Focus (first one big)", "Grid (all the same size)", "Ring (made for the round screen)", "Carousel (one at a time, animated)", "Media (video, GIF or image)", "Custom (I place the boxes)" });
        layoutRow.Controls.Add(_layout);
        col.Controls.Add(layoutRow);

        // What to show
        var box = new GroupBox { Text = "What to show (tick, then order with ↑ ↓)", Size = new Size(520, 250), Padding = new Padding(8), Margin = new Padding(0, 8, 0, 0) };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var arrows = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Margin = new Padding(6, 0, 0, 0) };
        var up = new Button { Text = "↑", Width = 36 };
        var down = new Button { Text = "↓", Width = 36 };
        up.Click += (_, _) => MoveSelected(-1);
        down.Click += (_, _) => MoveSelected(1);
        arrows.Controls.Add(up);
        arrows.Controls.Add(down);
        t.Controls.Add(_metrics, 0, 0);
        t.Controls.Add(arrows, 1, 0);
        box.Controls.Add(t);
        _metricsBox = box;
        col.Controls.Add(box);

        // Carousel / pages timing
        var carouselRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        carouselRow.Controls.Add(new Label { Text = "Next page every", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        carouselRow.Controls.Add(_seconds);
        carouselRow.Controls.Add(new Label { Text = "s, animation:", AutoSize = true, Margin = new Padding(2, 6, 6, 0) });
        // Same order as TransitionKind.
        _transition.Items.AddRange(new object[] { "Slide", "Slide up", "Fade", "Zoom", "Flip", "Circle", "Spin", "Random", "No animation" });
        carouselRow.Controls.Add(_transition);
        _carouselRow = carouselRow;
        col.Controls.Add(carouselRow);

        // Full-screen style
        var styleRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
        styleRow.Controls.Add(new Label { Text = "Full-screen style:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        // Same order as SoloStyle.
        _soloStyle.Items.AddRange(new object[] { "Arc gauge", "Thin ring", "Bar under the value", "Liquid fill", "Number only", "Stacked (like MSI)" });
        styleRow.Controls.Add(_soloStyle);
        _styleRow = styleRow;
        col.Controls.Add(styleRow);

        // Media
        var mediaBox = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        var mediaRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        var mediaBrowse = new Button { Text = "…", Width = 32 };
        mediaRow.Controls.Add(new Label { Text = "Media file:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        mediaRow.Controls.Add(_mediaPath);
        mediaRow.Controls.Add(mediaBrowse);
        var overlayRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        overlayRow.Controls.Add(new Label { Text = "On top of the media:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        _overlay.Items.AddRange(new object[] { "Nothing", "Clock", "First ticked value" }); // same order as MediaOverlay
        overlayRow.Controls.Add(_overlay);
        mediaBox.Controls.Add(mediaRow);
        mediaBox.Controls.Add(overlayRow);
        mediaBrowse.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "Videos, GIFs and images|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv;*.webm;*.gif;*.png;*.jpg;*.jpeg;*.bmp|All files|*.*" };
            if (dlg.ShowDialog(this) == DialogResult.OK) _mediaPath.Text = dlg.FileName;
        };
        _mediaBox = mediaBox;
        col.Controls.Add(mediaBox);

        // Custom: the box editor (added once the window is scaled)
        _customHost.Margin = new Padding(0, 6, 0, 0);
        col.Controls.Add(_customHost);
        col.Controls.Add(_hint);
        return col;
    }

    Control BuildLook()
    {
        var lf = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
        lf.Controls.Add(Lbl("Accent color"), 0, 0);
        lf.Controls.Add(_accent, 1, 0);
        lf.Controls.Add(Lbl("Background color"), 0, 1);
        lf.Controls.Add(_bgColor, 1, 1);
        lf.Controls.Add(Lbl("Background"), 0, 2);
        // Same order as BackgroundKind.
        _bgKind.Items.AddRange(new object[] { "Plain color", "My image or GIF", "Glow", "Aurora (animated)", "Starfield (animated)", "Pulse rings (animated)", "Waves (animated)", "Deep space (animated)" });
        lf.Controls.Add(_bgKind, 1, 2);
        lf.Controls.Add(Lbl("Image / GIF file"), 0, 3);
        var pathRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        var browse = new Button { Text = "…", Width = 32 };
        var clear = new Button { Text = "✕", Width = 32 };
        pathRow.Controls.Add(_bgPath);
        pathRow.Controls.Add(browse);
        pathRow.Controls.Add(clear);
        lf.Controls.Add(pathRow, 1, 3);
        lf.Controls.Add(Lbl("Darken image"), 0, 4);
        lf.Controls.Add(_dim, 1, 4);
        lf.Controls.Add(Lbl("Animation speed"), 0, 5);
        _fps.Items.AddRange(new object[] { "15 fps", "30 fps", "60 fps" });
        lf.Controls.Add(_fps, 1, 5);
        lf.Controls.Add(Lbl("AIO screen brightness"), 0, 6);
        lf.Controls.Add(Flow(_bright, _brightValue), 1, 6);
        lf.Controls.Add(_nightDim, 0, 7);
        _nightDim.Margin = new Padding(0, 7, 6, 0);
        lf.Controls.Add(Flow(_nightFrom, new Label { Text = "to", AutoSize = true, Margin = new Padding(4, 6, 4, 0) }, _nightTo), 1, 7);
        lf.Controls.Add(Lbl("Night brightness"), 0, 8);
        lf.Controls.Add(Flow(_nightBright, _nightValue), 1, 8);
        _bright.ValueChanged += (_, _) => _brightValue.Text = _bright.Value + " %";
        _nightBright.ValueChanged += (_, _) => _nightValue.Text = _nightBright.Value + " %";
        _nightDim.CheckedChanged += (_, _) => _nightFrom.Enabled = _nightTo.Enabled = _nightBright.Enabled = _nightDim.Checked;
        _liveBrightness.Tick += (_, _) => PreviewBrightness();
        FormClosed += (_, _) => RestoreBrightness();
        int row = 9;
        foreach (var c in new Control[] { _fahrenheit, _clock24, _round, _smooth, _gpu })
        {
            lf.Controls.Add(c, 0, row++);
            lf.SetColumnSpan(c, 2);
        }
        _bgKind.SelectedIndexChanged += (_, _) =>
        {
            bool image = _bgKind.SelectedIndex == (int)BackgroundKind.Image;
            pathRow.Enabled = image;
            _dim.Enabled = image;
        };
        _accent.Click += (_, _) => PickColor(_accent);
        _bgColor.Click += (_, _) => PickColor(_bgColor);
        browse.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "Images and GIFs|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*" };
            if (dlg.ShowDialog(this) == DialogResult.OK) _bgPath.Text = dlg.FileName;
        };
        clear.Click += (_, _) => _bgPath.Text = "";
        return lf;
    }

    Control BuildBehavior()
    {
        var bf = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var refreshRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        refreshRow.Controls.Add(new Label { Text = "Refresh every", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        refreshRow.Controls.Add(_refresh);
        refreshRow.Controls.Add(new Label { Text = "ms", AutoSize = true, Margin = new Padding(4, 6, 0, 0) });
        _screenOn.Margin = new Padding(0, 0, 0, 10);
        bf.Controls.Add(_screenOn);
        bf.Controls.Add(refreshRow);
        foreach (var c in new Control[] { _guard, _pause, _rescue, _pauseAnim, _cpuTemp, _startup, _trayIcon, _closeStops })
        {
            c.Margin = new Padding(0, 4, 0, 4);
            bf.Controls.Add(c);
        }
        bf.Controls.Add(new Label
        {
            Text = "The screen runs on its own. Closing this window frees all its memory.\nWithout the tray icon, start AioScreen.exe again to come back here.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 8, 0, 0),
        });
        _guard.CheckedChanged += (_, _) => _pause.Enabled = _guard.Checked;
        return bf;
    }

    Control BuildButtons()
    {
        var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        var close = new Button { Text = "Close", Width = 90 };
        var ok = new Button { Text = "OK", Width = 90 };
        var apply = new Button { Text = "Apply", Width = 90 };
        close.Click += (_, _) => Close();
        apply.Click += (_, _) => ApplyNow();
        ok.Click += (_, _) => { if (ApplyNow()) Close(); };
        row.Controls.Add(close);
        row.Controls.Add(ok);
        row.Controls.Add(apply);
        row.Controls.Add(new Label { Text = "The preview shows your changes at once; Apply or OK sends them to the AIO.", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 7, 12, 0) });
        CancelButton = close;
        return row;
    }

    static FlowLayoutPanel Flow(params Control[] controls)
    {
        var f = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
        f.Controls.AddRange(controls);
        return f;
    }

    /// <summary>The AIO follows the sliders while you drag them (the panel itself, not just the preview).</summary>
    void PreviewBrightness()
    {
        _liveBrightness.Stop();
        int target = _s.TargetBrightness(DateTime.Now);
        if (target == _liveSent) return;
        _liveSent = target;
        _liveChanged = true;
        Task.Run(() => { try { AioHid.SetBrightness(target); } catch { } });
    }

    /// <summary>Closed without Apply/OK after moving a slider: put the saved brightness back on the panel.</summary>
    void RestoreBrightness()
    {
        _liveBrightness.Dispose();
        if (!_liveChanged) return;
        try { AioHid.SetBrightness(AppSettings.Load().TargetBrightness(DateTime.Now)); } catch { }
    }

    static Label Lbl(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 7, 10, 0) };

    // ---- live preview ---------------------------------------------------------------------------

    /// <summary>Every control of the tabs updates the working settings and the preview when it changes.</summary>
    void WireChanges(Control root)
    {
        foreach (Control c in root.Controls)
        {
            if (c == _customHost) continue; // the box editor updates the preview itself
            switch (c)
            {
                case CheckedListBox list: list.ItemCheck += (_, _) => BeginInvoke(OnChanged); break; // fires before the tick changes
                case CheckBox cb: cb.CheckedChanged += (_, _) => OnChanged(); break;
                case ComboBox combo: combo.SelectedIndexChanged += (_, _) => OnChanged(); break;
                case NumericUpDown num: num.ValueChanged += (_, _) => OnChanged(); break;
                case TrackBar bar: bar.ValueChanged += (_, _) => OnChanged(); break;
                case DateTimePicker time: time.ValueChanged += (_, _) => OnChanged(); break;
                case TextBox box: box.TextChanged += (_, _) => OnChanged(); break;
                case Button b when b == _accent || b == _bgColor: b.BackColorChanged += (_, _) => OnChanged(); break;
            }
            WireChanges(c);
        }
    }

    void OnChanged()
    {
        if (_loading) return;
        Collect();
        UpdateSections();
        _editor.SettingsChanged();
        _liveBrightness.Stop();
        _liveBrightness.Start();
    }

    /// <summary>Shows only what matters for the chosen layout.</summary>
    void UpdateSections()
    {
        var layout = (ScreenLayout)Math.Max(0, _layout.SelectedIndex);
        _metricsBox.Visible = layout != ScreenLayout.Custom;
        _carouselRow.Visible = layout is ScreenLayout.Carousel or ScreenLayout.Custom;
        _styleRow.Visible = layout is not (ScreenLayout.Custom or ScreenLayout.Media);
        _mediaBox.Visible = layout == ScreenLayout.Media;
        _customHost.Visible = layout == ScreenLayout.Custom;
        _hint.Text = layout switch
        {
            ScreenLayout.Custom => "Several pages take turns with the timing and animation above.\nPresets start from the values ticked for the other layouts.",
            ScreenLayout.Media => "\"First ticked value\" uses the list of the other layouts.",
            _ => "Only one ticked: it fills the whole screen.\nRing shows the first 5, Focus up to 7, Carousel all of them.",
        };
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        Control? active = ActiveControl;
        while (active is ContainerControl { ActiveControl: { } inner }) active = inner;
        return _editor.HandleKey(keyData, active) || base.ProcessCmdKey(ref msg, keyData);
    }

    // ---- values ---------------------------------------------------------------------------------

    void LoadValues()
    {
        // Ticked metrics first, in their screen order, then the rest.
        foreach (var id in _s.Metrics) _metrics.Items.Add(new Item(id), true);
        foreach (var m in MetricCatalog.All.Where(m => !_s.Metrics.Contains(m.Id))) _metrics.Items.Add(new Item(m.Id), false);

        _layout.SelectedIndex = Math.Clamp((int)_s.Layout, 0, _layout.Items.Count - 1);
        _round.Checked = _s.RoundScreen;
        _smooth.Checked = _s.SmoothAnimations;
        _gpu.Checked = _s.GpuDrawing;
        _seconds.Value = Math.Clamp(_s.CarouselSeconds, 2, 120);
        _transition.SelectedIndex = Math.Clamp((int)_s.Transition, 0, _transition.Items.Count - 1);
        _soloStyle.SelectedIndex = Math.Clamp((int)_s.SoloStyle, 0, _soloStyle.Items.Count - 1);
        _bgKind.SelectedIndex = Math.Clamp((int)_s.Background, 0, _bgKind.Items.Count - 1);
        _fps.SelectedIndex = _s.AnimationFps <= 15 ? 0 : _s.AnimationFps <= 30 ? 1 : 2;
        _pauseAnim.Checked = _s.PauseAnimationsWhileGaming;
        _mediaPath.Text = _s.MediaPath ?? "";
        _overlay.SelectedIndex = Math.Clamp((int)_s.MediaOverlay, 0, _overlay.Items.Count - 1);
        _refresh.Value = Math.Clamp(_s.RefreshMs, 250, 10000);
        SetSwatch(_accent, Renderer.ParseColor(_s.AccentColor, Color.DeepSkyBlue));
        SetSwatch(_bgColor, Renderer.ParseColor(_s.BackgroundColor, Color.Black));
        _bgPath.Text = _s.BackgroundImage ?? "";
        _dim.Value = Math.Clamp(_s.BackgroundDimPercent, 0, 90);
        _fahrenheit.Checked = _s.Fahrenheit;
        _clock24.Checked = _s.Clock24h;
        _guard.Checked = _s.CursorGuard;
        _pause.Checked = _s.PauseGuardInFullscreen;
        _pause.Enabled = _s.CursorGuard;
        _rescue.Checked = _s.RescueWindows;
        _startup.Checked = Startup.IsEnabled();
        _trayIcon.Checked = _s.ShowTrayIcon;
        _closeStops.Checked = _s.CloseStopsScreen;
        _cpuTemp.Checked = _s.CpuTempHelper;
        _screenOn.Checked = _s.ScreenOn;
        _bright.Value = Math.Clamp(_s.Brightness, AioHid.MinBrightness, 100);
        _brightValue.Text = _bright.Value + " %";
        _nightBright.Value = Math.Clamp(_s.NightBrightness, AioHid.MinBrightness, 100);
        _nightValue.Text = _nightBright.Value + " %";
        _nightFrom.Value = DateTime.Today + (TimeSpan.TryParse(_s.NightFrom, out var nf) ? nf : new TimeSpan(23, 0, 0));
        _nightTo.Value = DateTime.Today + (TimeSpan.TryParse(_s.NightTo, out var nt) ? nt : new TimeSpan(8, 0, 0));
        _nightDim.Checked = _s.NightDim;
        _nightFrom.Enabled = _nightTo.Enabled = _nightBright.Enabled = _s.NightDim;
    }

    bool ApplyNow()
    {
        var path = _bgPath.Text.Trim();
        if (path.Length > 0 && !File.Exists(path))
        {
            MessageBox.Show(this, "The background file was not found:\n" + path, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (_cpuTemp.Checked != _s.CpuTempHelper && !SetCpuTemp(_cpuTemp.Checked))
        {
            _cpuTemp.Checked = _s.CpuTempHelper;
        _screenOn.Checked = _s.ScreenOn;
        _bright.Value = Math.Clamp(_s.Brightness, AioHid.MinBrightness, 100);
        _brightValue.Text = _bright.Value + " %";
        _nightBright.Value = Math.Clamp(_s.NightBrightness, AioHid.MinBrightness, 100);
        _nightValue.Text = _nightBright.Value + " %";
        _nightFrom.Value = DateTime.Today + (TimeSpan.TryParse(_s.NightFrom, out var nf) ? nf : new TimeSpan(23, 0, 0));
        _nightTo.Value = DateTime.Today + (TimeSpan.TryParse(_s.NightTo, out var nt) ? nt : new TimeSpan(8, 0, 0));
        _nightDim.Checked = _s.NightDim;
        _nightFrom.Enabled = _nightTo.Enabled = _nightBright.Enabled = _s.NightDim; // refused or failed: keep what was there
            return false;
        }
        Collect();
        try
        {
            _s.Save();
            Startup.Set(_startup.Checked, _s.ShowTrayIcon);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "Settings could not be saved:\n" + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        _apply(_s.Clone());
        return true;
    }

    /// <summary>Creates or removes the CPU temperature helper task (Windows asks for admin). False if it did not happen.</summary>
    bool SetCpuTemp(bool on)
    {
        if (on && !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll")))
        {
            MessageBox.Show(this, "PawnIO is not installed. Install it from pawnio.eu (official edition), then tick this again.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        if (SensorsHelper.RunElevated(on ? "--install-sensors" : "--remove-sensors"))
        {
            _s.CpuTempHelper = on;
            return true;
        }
        MessageBox.Show(this, on ? "The CPU temperature helper was not set up (admin prompt refused or failed). See the log." : "The CPU temperature helper could not be removed. See the log.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    /// <summary>Copies the tabs' values into the working settings (not saved). Pages are edited in place by the editor.</summary>
    void Collect()
    {
        var path = _bgPath.Text.Trim();
        _s.Metrics = _metrics.CheckedItems.Cast<Item>().Select(i => i.Id).ToList();
        _s.Layout = (ScreenLayout)Math.Max(0, _layout.SelectedIndex);
        _s.RoundScreen = _round.Checked;
        _s.SmoothAnimations = _smooth.Checked;
        _s.GpuDrawing = _gpu.Checked;
        _s.CarouselSeconds = (int)_seconds.Value;
        _s.Transition = (TransitionKind)Math.Max(0, _transition.SelectedIndex);
        _s.SoloStyle = (SoloStyle)Math.Max(0, _soloStyle.SelectedIndex);
        _s.Background = (BackgroundKind)Math.Max(0, _bgKind.SelectedIndex);
        _s.AnimationFps = _fps.SelectedIndex switch { 0 => 15, 2 => 60, _ => 30 };
        _s.PauseAnimationsWhileGaming = _pauseAnim.Checked;
        var media = _mediaPath.Text.Trim();
        _s.MediaPath = media.Length > 0 ? media : null;
        _s.MediaOverlay = (MediaOverlay)Math.Max(0, _overlay.SelectedIndex);
        _s.RefreshMs = (int)_refresh.Value;
        _s.AccentColor = ColorTranslator.ToHtml(_accent.BackColor);
        _s.BackgroundColor = ColorTranslator.ToHtml(_bgColor.BackColor);
        _s.BackgroundImage = path.Length > 0 ? path : null;
        _s.BackgroundDimPercent = _dim.Value;
        _s.Fahrenheit = _fahrenheit.Checked;
        _s.Clock24h = _clock24.Checked;
        _s.CursorGuard = _guard.Checked;
        _s.PauseGuardInFullscreen = _pause.Checked;
        _s.RescueWindows = _rescue.Checked;
        _s.ShowTrayIcon = _trayIcon.Checked;
        _s.CloseStopsScreen = _closeStops.Checked;
        _s.ScreenOn = _screenOn.Checked;
        _s.Brightness = _bright.Value;
        _s.NightDim = _nightDim.Checked;
        _s.NightBrightness = _nightBright.Value;
        _s.NightFrom = _nightFrom.Value.ToString("HH:mm");
        _s.NightTo = _nightTo.Value.ToString("HH:mm");
    }

    void MoveSelected(int delta)
    {
        int i = _metrics.SelectedIndex;
        int j = i + delta;
        if (i < 0 || j < 0 || j >= _metrics.Items.Count) return;
        var item = _metrics.Items[i];
        bool chk = _metrics.GetItemChecked(i);
        _metrics.Items.RemoveAt(i);
        _metrics.Items.Insert(j, item);
        _metrics.SetItemChecked(j, chk);
        _metrics.SelectedIndex = j;
        OnChanged();
    }

    void PickColor(Button b)
    {
        using var dlg = new ColorDialog { Color = b.BackColor, FullOpen = true };
        if (dlg.ShowDialog(this) == DialogResult.OK) SetSwatch(b, dlg.Color);
    }

    static void SetSwatch(Button b, Color c)
    {
        b.BackColor = c;
        b.ForeColor = c.GetBrightness() > 0.55f ? Color.Black : Color.White;
        b.Text = ColorTranslator.ToHtml(c);
    }

    sealed record Item(string Id)
    {
        public override string ToString() => MetricCatalog.NameOf(Id);
    }
}

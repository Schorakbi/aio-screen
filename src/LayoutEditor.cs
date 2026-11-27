using System.Drawing.Drawing2D;
using System.Text.Json;
using AioScreen.Sensors;

namespace AioScreen;

/// <summary>
/// The live preview of the settings window (left side), and the box editor of the Custom layout (Layout tab).
/// The preview always shows the chosen layout with real values and the real background; on the Custom layout
/// boxes are dragged, resized with their handles and styled one by one, on one or more pages.
/// </summary>
internal sealed class LayoutEditor : IDisposable
{
    const float Snap = 6;     // design pixels
    const float MinSize = 20; // design pixels

    readonly AppSettings _s;
    readonly Form _host;
    readonly LoadedImage _media = new();
    Control _pageRow = null!, _help = null!;
    public Control PreviewColumn { get; }
    public Control BoxPanel { get; }
    readonly SensorHub _hub = new();
    readonly Renderer _renderer = new();
    readonly LoadedImage _background = new();
    readonly Dictionary<string, LoadedImage> _images = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    readonly System.Windows.Forms.Timer _sensorTimer = new() { Interval = 1000 };
    readonly System.Windows.Forms.Timer _frameTimer = new();
    readonly Stack<string> _undo = new();

    readonly Canvas _canvas;
    readonly ListBox _list = new() { IntegralHeight = false };
    readonly Label _kindLabel = new() { AutoSize = true, Font = new Font("Segoe UI", 10f, FontStyle.Bold), Margin = new Padding(0, 4, 0, 6) };
    readonly ComboBox _metric = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox _style = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly CheckBox _ownColor = new() { Text = "Own color", AutoSize = true };
    readonly Button _color = new() { FlatStyle = FlatStyle.Flat, AutoSize = true };
    readonly TextBox _text = new() { Multiline = true, ScrollBars = ScrollBars.Vertical };
    readonly TextBox _image = new();
    readonly Button _browse = new() { Text = "…", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    readonly NumericUpDown _x = Num(), _y = Num(), _w = Num(), _h = Num();
    readonly CheckBox _snap = new() { Text = "Snap to the center and other boxes", AutoSize = true, Checked = true };
    readonly ComboBox _preset = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly TableLayoutPanel _props = new() { ColumnCount = 2, AutoSize = true };
    readonly FlowLayoutPanel _pageBar = new() { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
    readonly CheckBox _dots = new() { Text = "Dots", AutoSize = true };

    int _page;
    CustomBox? _clipboard; // copied box, kept while the window is open
    int _clipboardPage = -1;

    int _selected = -1;
    bool _loading;

    // Dragging
    enum Grip { None, Move, N, S, E, W, NE, NW, SE, SW }
    Grip _grip;
    PointF _dragStart;
    RectangleF _boxStart;
    string? _beforeDrag;
    float? _guideX, _guideY;

    List<List<CustomBox>> Pages => _s.CustomPages;
    List<CustomBox> Boxes => Pages[_page];

    /// <param name="settings">The settings window's working copy: pages are edited in place, the look is read live.</param>
    public LayoutEditor(Form host, AppSettings settings)
    {
        _host = host;
        _s = settings;
        if (Pages.Count == 0) Pages.Add(new());

        _canvas = new Canvas(this) { Size = new Size(S(480), S(480)), Margin = new Padding(S(12), S(4), S(12), S(4)) };
        PreviewColumn = BuildCanvasColumn();
        BoxPanel = BuildPanel();

        _hub.Update();
        _sensorTimer.Tick += (_, _) => { _hub.Update(); _canvas.Invalidate(); };
        _sensorTimer.Start();
        _frameTimer.Tick += (_, _) => _canvas.Invalidate();
        _dots.Checked = _s.CustomDots;
        _dots.CheckedChanged += (_, _) => { _s.CustomDots = _dots.Checked; _canvas.Invalidate(); };

        SettingsChanged();
        RefreshList();
        Select(Boxes.Count > 0 ? 0 : -1);
    }

    static readonly string[] VideoExtensions = { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm" };

    /// <summary>The settings window changed something (layout, colors, background...): follow it in the preview.</summary>
    public void SettingsChanged()
    {
        bool custom = _s.Layout == ScreenLayout.Custom;
        if (Pages.Count == 0) Pages.Add(new());
        if (custom && Pages.Count == 1 && Boxes.Count == 0)
        {
            Boxes.AddRange(Presets.Build(0, _s.Metrics)); // a starting point instead of an empty screen
            RefreshList();
        }
        _page = Math.Clamp(_page, 0, Pages.Count - 1);
        _pageRow.Visible = custom;
        _help.Visible = custom;

        _background.Load(_s.Background == BackgroundKind.Image ? _s.BackgroundImage : null, OnImageFrame);
        var media = _s.Layout == ScreenLayout.Media ? _s.MediaPath : null;
        _media.Load(media != null && !VideoExtensions.Contains(Path.GetExtension(media).ToLowerInvariant()) ? media : null, OnImageFrame);
        _frameTimer.Interval = 1000 / Math.Clamp(_s.AnimationFps, 5, 30);
        _frameTimer.Enabled = BackgroundPainter.IsAnimated(_s.Background) && _s.Layout != ScreenLayout.Media;
        RefreshImages();
        RefreshPages();
        _canvas.Invalidate();
    }

    void OnImageFrame(object? sender, EventArgs e)
    {
        if (_host.IsHandleCreated) _host.BeginInvoke(_canvas.Invalidate);
    }

    int S(int logical) => _host.LogicalToDeviceUnits(logical);

    static NumericUpDown Num() => new() { Minimum = -480, Maximum = 960, DecimalPlaces = 0, Width = 64 };

    // ---- layout of the window -------------------------------------------------------------------

    Control BuildCanvasColumn()
    {
        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var pageRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(S(12), S(8), 0, 0) };
        _pageRow = pageRow;
        pageRow.Controls.Add(new Label { Text = "Pages:", AutoSize = true, Margin = new Padding(0, S(7), S(4), 0) });
        pageRow.Controls.Add(_pageBar);
        pageRow.Controls.Add(Btn("+ Page", AddPage));
        pageRow.Controls.Add(Btn("Copy", DuplicatePage));
        pageRow.Controls.Add(Btn("Delete", DeletePage));
        pageRow.Controls.Add(Btn("◀", () => MovePage(-1)));
        pageRow.Controls.Add(Btn("▶", () => MovePage(1)));
        _dots.Margin = new Padding(S(6), S(6), 0, 0);
        pageRow.Controls.Add(_dots);
        col.Controls.Add(pageRow);
        col.Controls.Add(_canvas);
        col.Controls.Add(_help = new Label
        {
            Text = "Drag a box to move it, drag its handles to resize it.\nArrows: move 1 px (Shift: 10).  Del: delete.  Ctrl+D: duplicate.  Ctrl+Z: undo.\nCtrl+C / Ctrl+X, then Ctrl+V on another page: copy or move a box (same place).\nThe dark corners are hidden by the round screen. Changes show here at once; Apply sends them to the AIO.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(S(12), 0, 0, 0),
        });
        return col;
    }

    Control BuildPanel()
    {
        int w = S(330);
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(S(4), S(12), S(4), 0) };

        var add = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        add.Controls.Add(Btn("+ Value", () => AddBox(new CustomBox { Kind = BoxKind.Value, Metric = _s.Metrics.FirstOrDefault() ?? "GpuTemp", X = 160, Y = 190, W = 160, H = 100 })));
        add.Controls.Add(Btn("+ Text", () => AddBox(new CustomBox { Kind = BoxKind.Text, Text = "Hello", X = 160, Y = 210, W = 160, H = 60 })));
        add.Controls.Add(Btn("+ Image / GIF", AddImage));
        panel.Controls.Add(add);

        _list.Size = new Size(w, S(130));
        _list.SelectedIndexChanged += (_, _) => { if (!_loading) Select(_list.SelectedIndex); };
        panel.Controls.Add(_list);

        var order = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        order.Controls.Add(Btn("Bring forward", () => Reorder(1)));
        order.Controls.Add(Btn("Send back", () => Reorder(-1)));
        order.Controls.Add(Btn("Duplicate", Duplicate));
        order.Controls.Add(Btn("Delete", Delete));
        var clip = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        clip.Controls.Add(Btn("Copy (Ctrl+C)", CopyBox));
        clip.Controls.Add(Btn("Cut (Ctrl+X)", CutBox));
        clip.Controls.Add(Btn("Paste (Ctrl+V)", PasteBox));
        panel.Controls.Add(order);
        panel.Controls.Add(clip);

        panel.Controls.Add(_kindLabel);

        // Same order as BoxStyle.
        _style.Items.AddRange(new object[] { "Label + number", "Number only", "Arc gauge", "Thin ring", "Liquid fill", "Bar under the value", "Card with bar", "Stacked (like MSI)" });
        foreach (var m in MetricCatalog.All) _metric.Items.Add(m.Name);
        _metric.Width = _style.Width = S(200);
        _text.Size = new Size(S(200), S(54));
        _image.Width = S(166);
        _color.MinimumSize = new Size(S(90), 0);

        var colorRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        colorRow.Controls.Add(_ownColor);
        colorRow.Controls.Add(_color);
        var imageRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        imageRow.Controls.Add(_image);
        imageRow.Controls.Add(_browse);
        var pos = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        foreach (var (name, box) in new[] { ("X", _x), ("Y", _y), ("W", _w), ("H", _h) })
        {
            pos.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(0, S(6), S(2), 0) });
            box.Width = S(54);
            pos.Controls.Add(box);
        }

        AddProp("Shows", _metric);
        AddProp("Style", _style);
        AddProp("Color", colorRow);
        AddProp("Text", _text);
        AddProp("File", imageRow);
        AddProp("Place", pos);
        panel.Controls.Add(_props);
        panel.Controls.Add(_snap);

        var presetRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, S(14), 0, 0) };
        presetRow.Controls.Add(new Label { Text = "Start from:", AutoSize = true, Margin = new Padding(0, S(6), S(4), 0) });
        _preset.Items.AddRange(Presets.Names);
        _preset.SelectedIndex = 0;
        _preset.Width = S(150);
        presetRow.Controls.Add(_preset);
        presetRow.Controls.Add(Btn("Use", () =>
        {
            PushUndo();
            Boxes.Clear();
            Boxes.AddRange(Presets.Build(_preset.SelectedIndex, _s.Metrics));
            Changed(structure: true);
            Select(0);
        }));
        panel.Controls.Add(presetRow);
        panel.Controls.Add(new Label
        {
            Text = "Presets use the values ticked for the other layouts, in their order.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
        });

        _metric.SelectedIndexChanged += (_, _) => Edit(b => b.Metric = MetricCatalog.All[Math.Max(0, _metric.SelectedIndex)].Id);
        _style.SelectedIndexChanged += (_, _) => Edit(b => b.Style = (BoxStyle)Math.Max(0, _style.SelectedIndex));
        _ownColor.CheckedChanged += (_, _) =>
        {
            _color.Enabled = _ownColor.Checked;
            Edit(b => b.Color = _ownColor.Checked ? ColorTranslator.ToHtml(_color.BackColor) : null);
        };
        _color.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { Color = _color.BackColor, FullOpen = true };
            if (dlg.ShowDialog(_host) != DialogResult.OK) return;
            SetSwatch(_color, dlg.Color);
            Edit(b => b.Color = ColorTranslator.ToHtml(dlg.Color));
        };
        _text.TextChanged += (_, _) => Edit(b => b.Text = _text.Text.Replace("\r\n", "\n"));
        _image.Leave += (_, _) => Edit(b => b.ImagePath = _image.Text.Trim().Length > 0 ? _image.Text.Trim() : null);
        _browse.Click += (_, _) =>
        {
            var path = PickImage();
            if (path == null) return;
            _image.Text = path;
            Edit(b => b.ImagePath = path);
        };
        _x.ValueChanged += (_, _) => Edit(b => b.X = (float)_x.Value);
        _y.ValueChanged += (_, _) => Edit(b => b.Y = (float)_y.Value);
        _w.ValueChanged += (_, _) => Edit(b => b.W = Math.Max(MinSize, (float)_w.Value));
        _h.ValueChanged += (_, _) => Edit(b => b.H = Math.Max(MinSize, (float)_h.Value));
        return panel;
    }

    void AddProp(string name, Control c)
    {
        int row = _props.RowCount++;
        _props.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(0, S(7), S(8), 0) }, 0, row);
        _props.Controls.Add(c, 1, row);
    }

    Button Btn(string text, Action onClick)
    {
        var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(S(4), 0, S(4), 0) };
        b.Click += (_, _) => onClick();
        return b;
    }

    // ---- boxes ----------------------------------------------------------------------------------

    CustomBox? Current => _selected >= 0 && _selected < Boxes.Count ? Boxes[_selected] : null;

    void AddBox(CustomBox b)
    {
        PushUndo();
        Boxes.Add(b);
        Changed(structure: true);
        Select(Boxes.Count - 1);
    }

    void AddImage()
    {
        var path = PickImage();
        if (path == null) return;
        AddBox(new CustomBox { Kind = BoxKind.Image, ImagePath = path, X = 165, Y = 165, W = 150, H = 150 });
    }

    string? PickImage()
    {
        using var dlg = new OpenFileDialog { Filter = "Images and GIFs|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*" };
        return dlg.ShowDialog(_host) == DialogResult.OK ? dlg.FileName : null;
    }

    void Duplicate()
    {
        if (Current is not CustomBox b) return;
        var copy = b.Copy();
        copy.X += 16;
        copy.Y += 16;
        AddBox(copy);
    }

    void CopyBox()
    {
        if (Current is not CustomBox b) return;
        _clipboard = b.Copy();
        _clipboardPage = _page;
    }

    void CutBox()
    {
        if (Current == null) return;
        CopyBox();
        _clipboardPage = -1; // pasting back on this page puts it exactly where it was
        Delete();
    }

    /// <summary>Pastes the copied box on the current page, at the same place (shifted a little on its own page, to be seen).</summary>
    void PasteBox()
    {
        if (_clipboard == null) return;
        var b = _clipboard.Copy();
        if (_clipboardPage == _page)
        {
            b.X += 16;
            b.Y += 16;
        }
        AddBox(b);
    }

    void Delete()
    {
        if (Current == null) return;
        PushUndo();
        Boxes.RemoveAt(_selected);
        Changed(structure: true);
        Select(Math.Min(_selected, Boxes.Count - 1));
    }

    void Reorder(int delta)
    {
        int j = _selected + delta;
        if (Current is not CustomBox b || j < 0 || j >= Boxes.Count) return;
        PushUndo();
        Boxes.RemoveAt(_selected);
        Boxes.Insert(j, b);
        Changed(structure: true);
        Select(j);
    }

    /// <summary>A property was changed in the panel: apply it to the selected box.</summary>
    void Edit(Action<CustomBox> change)
    {
        if (_loading || Current is not CustomBox b) return;
        PushUndo(merge: true);
        change(b);
        Changed(structure: false);
    }

    void Changed(bool structure)
    {
        RefreshImages();
        if (structure) RefreshList();
        else RefreshListText();
        _canvas.Invalidate();
    }

    void Select(int index)
    {
        _selected = index >= 0 && index < Boxes.Count ? index : -1;
        _loading = true;
        _list.SelectedIndex = _selected;
        _loading = false;
        LoadProperties();
        _canvas.Invalidate();
    }

    void LoadProperties()
    {
        _loading = true;
        var b = Current;
        _props.Enabled = b != null;
        _kindLabel.Text = b == null ? "Nothing selected" : b.Kind switch
        {
            BoxKind.Text => "Text box",
            BoxKind.Image => "Image box",
            _ => "Value box",
        };
        if (b != null)
        {
            _metric.SelectedIndex = Math.Max(0, Array.FindIndex(MetricCatalog.All, m => m.Id == b.Metric));
            _style.SelectedIndex = (int)b.Style;
            _ownColor.Checked = b.Color != null;
            _color.Enabled = b.Color != null;
            SetSwatch(_color, Renderer.ParseColor(b.Color ?? (b.Kind == BoxKind.Text ? "#FFFFFF" : _s.AccentColor), Color.DeepSkyBlue));
            _text.Text = b.Text.Replace("\n", "\r\n");
            _image.Text = b.ImagePath ?? "";
            SetPlace(b);
        }
        bool value = b?.Kind == BoxKind.Value;
        _metric.Enabled = _style.Enabled = value;
        _text.Enabled = b?.Kind == BoxKind.Text;
        _image.Enabled = _browse.Enabled = b?.Kind == BoxKind.Image;
        _ownColor.Enabled = b != null && b.Kind != BoxKind.Image;
        _loading = false;
    }

    void SetPlace(CustomBox b)
    {
        bool was = _loading;
        _loading = true;
        _x.Value = Clamp(_x, b.X);
        _y.Value = Clamp(_y, b.Y);
        _w.Value = Clamp(_w, b.W);
        _h.Value = Clamp(_h, b.H);
        _loading = was;
    }

    static decimal Clamp(NumericUpDown n, float v) => Math.Clamp((decimal)Math.Round(v), n.Minimum, n.Maximum);

    void RefreshList()
    {
        _loading = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        for (int i = 0; i < Boxes.Count; i++) _list.Items.Add(Describe(i));
        _list.EndUpdate();
        _list.SelectedIndex = _selected < Boxes.Count ? _selected : -1;
        _loading = false;
    }

    void RefreshListText()
    {
        if (_selected < 0 || _selected >= _list.Items.Count) return;
        _loading = true;
        _list.Items[_selected] = Describe(_selected);
        _loading = false;
    }

    string Describe(int i)
    {
        var b = Boxes[i];
        string what = b.Kind switch
        {
            BoxKind.Text => "Text: " + (b.Text.Split('\n')[0] is var t && t.Length > 20 ? t[..20] + "…" : b.Text.Split('\n')[0]),
            BoxKind.Image => "Image: " + Path.GetFileName(b.ImagePath ?? "(none)"),
            _ => MetricCatalog.NameOf(b.Metric) + " — " + _style.Items[(int)b.Style],
        };
        return $"{i + 1}. {what}";
    }

    void RefreshImages()
    {
        var wanted = Pages.SelectMany(p => p).Where(b => b.Kind == BoxKind.Image && !string.IsNullOrWhiteSpace(b.ImagePath)).Select(b => b.ImagePath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _images.Keys.Where(p => !wanted.Contains(p)).ToList())
        {
            _images[p].Dispose();
            _images.Remove(p);
        }
        foreach (var p in wanted.Where(p => !_images.ContainsKey(p)))
        {
            var img = new LoadedImage();
            img.Load(p, OnImageFrame);
            _images[p] = img;
        }
    }

    Image? BoxImage(string path)
    {
        if (!_images.TryGetValue(path, out var img)) return null;
        img.UpdateFrame();
        return img.Image;
    }

    // ---- undo -----------------------------------------------------------------------------------

    sealed record UndoState(int Page, List<List<CustomBox>> Pages);

    string Snapshot() => JsonSerializer.Serialize(new UndoState(_page, Pages));
    long _lastUndoPush;

    /// <summary>Saves the boxes before a change. <paramref name="merge"/>: typing or spinning within a second counts as one change.</summary>
    void PushUndo(bool merge = false)
    {
        long now = Environment.TickCount64;
        if (merge && now - _lastUndoPush < 1000 && _undo.Count > 0)
        {
            _lastUndoPush = now;
            return;
        }
        _lastUndoPush = now;
        _undo.Push(Snapshot());
        if (_undo.Count > 200) TrimUndo();
    }

    void TrimUndo()
    {
        var keep = _undo.Take(150).Reverse().ToList();
        _undo.Clear();
        foreach (var s in keep) _undo.Push(s);
    }

    void Undo()
    {
        if (_undo.Count == 0) return;
        var state = JsonSerializer.Deserialize<UndoState>(_undo.Pop());
        if (state == null || state.Pages.Count == 0) return;
        Pages.Clear();
        Pages.AddRange(state.Pages);
        _page = Math.Clamp(state.Page, 0, Pages.Count - 1);
        _lastUndoPush = 0;
        RefreshPages();
        Changed(structure: true);
        Select(Math.Min(_selected, Boxes.Count - 1));
    }

    // ---- pages ----------------------------------------------------------------------------------

    void ShowPage(int index)
    {
        _page = Math.Clamp(index, 0, Pages.Count - 1);
        RefreshPages();
        RefreshList();
        Select(Boxes.Count > 0 ? 0 : -1);
    }

    void AddPage()
    {
        PushUndo();
        Pages.Insert(_page + 1, new());
        ShowPage(_page + 1);
    }

    void DuplicatePage()
    {
        PushUndo();
        Pages.Insert(_page + 1, Boxes.Select(b => b.Copy()).ToList());
        ShowPage(_page + 1);
    }

    void DeletePage()
    {
        if (Pages.Count == 1)
        {
            if (Boxes.Count == 0) return;
            PushUndo();
            Boxes.Clear(); // the last page is emptied, never removed
            Changed(structure: true);
            Select(-1);
            return;
        }
        PushUndo();
        Pages.RemoveAt(_page);
        ShowPage(Math.Min(_page, Pages.Count - 1));
    }

    void MovePage(int delta)
    {
        int j = _page + delta;
        if (j < 0 || j >= Pages.Count) return;
        PushUndo();
        (Pages[_page], Pages[j]) = (Pages[j], Pages[_page]);
        ShowPage(j);
    }

    /// <summary>One button per page; the current one is highlighted.</summary>
    void RefreshPages()
    {
        _pageBar.SuspendLayout();
        foreach (Control c in _pageBar.Controls.Cast<Control>().ToList()) c.Dispose();
        _pageBar.Controls.Clear();
        for (int i = 0; i < Pages.Count; i++)
        {
            int index = i;
            var b = Btn((i + 1).ToString(), () => ShowPage(index));
            b.MinimumSize = new Size(S(34), 0);
            if (i == _page)
            {
                b.BackColor = Renderer.ParseColor(_s.AccentColor, Color.DeepSkyBlue);
                b.ForeColor = Color.Black;
                b.Font = new Font(_host.Font, FontStyle.Bold);
            }
            _pageBar.Controls.Add(b);
        }
        _pageBar.ResumeLayout();
    }

    // ---- keyboard -------------------------------------------------------------------------------

    /// <summary>Editor shortcuts, from the settings window. Only while the preview or the box panel has the focus.</summary>
    public bool HandleKey(Keys keyData, Control? active)
    {
        if (_s.Layout != ScreenLayout.Custom || !(PreviewColumn.ContainsFocus || BoxPanel.ContainsFocus)) return false;
        bool typing = active is TextBox or NumericUpDown or ComboBox;
        if (!typing)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.Z: Undo(); return true;
                case Keys.Control | Keys.D: Duplicate(); return true;
                case Keys.Control | Keys.C: CopyBox(); return true;
                case Keys.Control | Keys.X: CutBox(); return true;
                case Keys.Control | Keys.V: PasteBox(); return true;
                case Keys.Delete: Delete(); return true;
            }
            if (Current is CustomBox b && active is not ListBox)
            {
                float step = (keyData & Keys.Shift) != 0 ? 10 : 1;
                float dx = 0, dy = 0;
                switch (keyData & ~Keys.Shift)
                {
                    case Keys.Left: dx = -step; break;
                    case Keys.Right: dx = step; break;
                    case Keys.Up: dy = -step; break;
                    case Keys.Down: dy = step; break;
                }
                if (dx != 0 || dy != 0)
                {
                    PushUndo(merge: true);
                    b.X += dx;
                    b.Y += dy;
                    SetPlace(b);
                    _canvas.Invalidate();
                    return true;
                }
            }
        }
        return false;
    }

    // ---- canvas: drawing ------------------------------------------------------------------------

    void PaintCanvas(Graphics g, Rectangle area)
    {
        _renderer.BeginFrame(g);
        var accent = Renderer.ParseColor(_s.AccentColor, Color.DeepSkyBlue);
        if (_s.Layout != ScreenLayout.Custom)
        {
            PaintOtherLayout(g, area);
            if (_s.RoundScreen) Renderer.MaskRound(g, area);
            return;
        }

        _background.UpdateFrame();
        _renderer.DrawBackground(g, area, _s, _background.Image, _clock.Elapsed.TotalSeconds);
        for (int i = 0; i < Boxes.Count; i++)
            _renderer.DrawBox(g, area, Boxes[i], _page * 1000 + i, accent, id => _hub.Get(id, _s), BoxImage);
        if (Pages.Count > 1 && _s.CustomDots) Renderer.DrawDots(g, area, Pages.Count, _page, accent);

        if (_s.RoundScreen)
        {
            // What the round screen hides: darkened, not black, so boxes there can still be found.
            using var path = new GraphicsPath(FillMode.Alternate);
            path.AddRectangle(area);
            path.AddEllipse(area);
            using var shade = new SolidBrush(Color.FromArgb(185, 0, 0, 0));
            g.FillPath(shade, path);
            using var edge = new Pen(Color.FromArgb(70, 255, 255, 255), 1);
            g.DrawEllipse(edge, area.X, area.Y, area.Width - 1, area.Height - 1);
        }

        // Outlines of every box, the selected one with handles.
        using (var outline = new Pen(Color.FromArgb(90, 255, 255, 255), 1) { DashStyle = DashStyle.Dash })
            for (int i = 0; i < Boxes.Count; i++)
                if (i != _selected) g.DrawRectangle(outline, Rect(Renderer.ToScreen(Boxes[i].Bounds, area)));

        if (Current is CustomBox sel)
        {
            var r = Renderer.ToScreen(sel.Bounds, area);
            using var pen = new Pen(Color.FromArgb(230, 255, 255, 255), 1.5f);
            g.DrawRectangle(pen, Rect(r));
            using var fill = new SolidBrush(accent);
            foreach (var (_, p) in Handles(r))
            {
                float hs = S(4);
                g.FillRectangle(fill, p.X - hs, p.Y - hs, 2 * hs, 2 * hs);
                g.DrawRectangle(Pens.White, p.X - hs, p.Y - hs, 2 * hs, 2 * hs);
            }
        }

        using var guide = new Pen(Color.FromArgb(220, 255, 64, 160), 1) { DashStyle = DashStyle.Dot };
        if (_guideX is float gx)
        {
            float x = Renderer.ToScreen(new RectangleF(gx, 0, 0, 0), area).X;
            g.DrawLine(guide, x, area.Top, x, area.Bottom);
        }
        if (_guideY is float gy)
        {
            float y = Renderer.ToScreen(new RectangleF(0, gy, 0, 0), area).Y;
            g.DrawLine(guide, area.Left, y, area.Right, y);
        }
    }

    /// <summary>Preview of the non-editable layouts, as the AIO draws them (carousel: its first page).</summary>
    void PaintOtherLayout(Graphics g, Rectangle area)
    {
        if (_s.Layout == ScreenLayout.Media)
        {
            g.Clear(Color.Black);
            var media = _s.MediaPath;
            if (_media.Image != null)
            {
                _media.UpdateFrame();
                Renderer.DrawCover(g, _media.Image, area);
            }
            else
            {
                Renderer.DrawMessage(g, area, string.IsNullOrWhiteSpace(media) ? "Choose a video, GIF or image\nin the Layout tab"
                    : File.Exists(media) ? "Video: " + Path.GetFileName(media) + "\n(plays on the AIO)" : "File not found:\n" + Path.GetFileName(media));
            }
            return;
        }
        _background.UpdateFrame();
        _renderer.DrawBackground(g, area, _s, _background.Image, _clock.Elapsed.TotalSeconds);
        _renderer.DrawForeground(g, area, _s, _s.Metrics.Select(id => _hub.Get(id, _s)).ToList());
    }

    static Rectangle Rect(RectangleF r) => Rectangle.Round(r);

    static IEnumerable<(Grip, PointF)> Handles(RectangleF r)
    {
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        yield return (Grip.NW, new PointF(r.Left, r.Top));
        yield return (Grip.N, new PointF(cx, r.Top));
        yield return (Grip.NE, new PointF(r.Right, r.Top));
        yield return (Grip.E, new PointF(r.Right, cy));
        yield return (Grip.SE, new PointF(r.Right, r.Bottom));
        yield return (Grip.S, new PointF(cx, r.Bottom));
        yield return (Grip.SW, new PointF(r.Left, r.Bottom));
        yield return (Grip.W, new PointF(r.Left, cy));
    }

    // ---- canvas: mouse --------------------------------------------------------------------------

    (Grip grip, int index) HitTest(Point p, Rectangle area)
    {
        float reach = S(7);
        if (Current is CustomBox sel)
        {
            var r = Renderer.ToScreen(sel.Bounds, area);
            foreach (var (grip, h) in Handles(r))
                if (Math.Abs(p.X - h.X) <= reach && Math.Abs(p.Y - h.Y) <= reach) return (grip, _selected);
            if (r.Contains(p)) return (Grip.Move, _selected);
        }
        for (int i = Boxes.Count - 1; i >= 0; i--) // topmost first
            if (Renderer.ToScreen(Boxes[i].Bounds, area).Contains(p)) return (Grip.Move, i);
        return (Grip.None, -1);
    }

    void MouseDownCanvas(MouseEventArgs e, Rectangle area)
    {
        _canvas.Focus();
        if (_s.Layout != ScreenLayout.Custom) return;
        if (e.Button != MouseButtons.Left) return;
        var (grip, index) = HitTest(e.Location, area);
        if (index != _selected) Select(index);
        if (grip == Grip.None || Current is not CustomBox b) return;
        _grip = grip;
        _dragStart = Renderer.ToDesign(e.Location, area);
        _boxStart = b.Bounds;
        _beforeDrag = Snapshot();
    }

    void MouseMoveCanvas(MouseEventArgs e, Rectangle area)
    {
        if (_s.Layout != ScreenLayout.Custom) return;
        if (_grip == Grip.None || Current is not CustomBox b)
        {
            _canvas.Cursor = HitTest(e.Location, area).grip switch
            {
                Grip.Move => Cursors.SizeAll,
                Grip.N or Grip.S => Cursors.SizeNS,
                Grip.E or Grip.W => Cursors.SizeWE,
                Grip.NE or Grip.SW => Cursors.SizeNESW,
                Grip.NW or Grip.SE => Cursors.SizeNWSE,
                _ => Cursors.Default,
            };
            return;
        }

        var d = Renderer.ToDesign(e.Location, area);
        float dx = d.X - _dragStart.X, dy = d.Y - _dragStart.Y;
        var r = _boxStart;
        float left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;
        bool snap = _snap.Checked && (Control.ModifierKeys & Keys.Alt) == 0; // Alt: no snapping while held
        _guideX = _guideY = null;

        if (_grip == Grip.Move)
        {
            left += dx; right += dx; top += dy; bottom += dy;
            if (snap)
            {
                float sx = SnapOffset(new[] { left, (left + right) / 2, right }, XTargets(), out _guideX);
                float sy = SnapOffset(new[] { top, (top + bottom) / 2, bottom }, YTargets(), out _guideY);
                left += sx; right += sx; top += sy; bottom += sy;
            }
        }
        else
        {
            if (_grip is Grip.W or Grip.NW or Grip.SW) left = Math.Min(left + dx, right - MinSize);
            if (_grip is Grip.E or Grip.NE or Grip.SE) right = Math.Max(right + dx, left + MinSize);
            if (_grip is Grip.N or Grip.NW or Grip.NE) top = Math.Min(top + dy, bottom - MinSize);
            if (_grip is Grip.S or Grip.SW or Grip.SE) bottom = Math.Max(bottom + dy, top + MinSize);
            if ((Control.ModifierKeys & Keys.Shift) != 0 && _grip is Grip.NE or Grip.NW or Grip.SE or Grip.SW)
            {
                // Shift: keep the box's proportions.
                float ratio = _boxStart.Width / _boxStart.Height;
                float h = bottom - top, w = h * ratio;
                if (_grip is Grip.NW or Grip.SW) left = right - w; else right = left + w;
            }
            else if (snap)
            {
                if (_grip is Grip.W or Grip.NW or Grip.SW) left += SnapOffset(new[] { left }, XTargets(), out _guideX);
                if (_grip is Grip.E or Grip.NE or Grip.SE) right += SnapOffset(new[] { right }, XTargets(), out _guideX);
                if (_grip is Grip.N or Grip.NW or Grip.NE) top += SnapOffset(new[] { top }, YTargets(), out _guideY);
                if (_grip is Grip.S or Grip.SW or Grip.SE) bottom += SnapOffset(new[] { bottom }, YTargets(), out _guideY);
            }
        }

        b.Bounds = RectangleF.FromLTRB(MathF.Round(left), MathF.Round(top), MathF.Round(right), MathF.Round(bottom));
        SetPlace(b);
        _canvas.Invalidate();
    }

    void MouseUpCanvas()
    {
        if (_grip == Grip.None) return;
        _grip = Grip.None;
        _guideX = _guideY = null;
        if (_beforeDrag != null && _beforeDrag != Snapshot())
        {
            _undo.Push(_beforeDrag);
            _lastUndoPush = 0;
        }
        _beforeDrag = null;
        _canvas.Invalidate();
    }

    IEnumerable<float> XTargets()
    {
        yield return 0; yield return 240; yield return 480;
        for (int i = 0; i < Boxes.Count; i++)
            if (i != _selected) { var r = Boxes[i].Bounds; yield return r.Left; yield return r.Left + r.Width / 2; yield return r.Right; }
    }

    IEnumerable<float> YTargets()
    {
        yield return 0; yield return 240; yield return 480;
        for (int i = 0; i < Boxes.Count; i++)
            if (i != _selected) { var r = Boxes[i].Bounds; yield return r.Top; yield return r.Top + r.Height / 2; yield return r.Bottom; }
    }

    /// <summary>The smallest shift that puts one of <paramref name="edges"/> on a target, if within the snap distance.</summary>
    static float SnapOffset(float[] edges, IEnumerable<float> targets, out float? guide)
    {
        float best = Snap + 1;
        guide = null;
        foreach (var t in targets)
            foreach (var e in edges)
                if (Math.Abs(t - e) < Math.Abs(best))
                {
                    best = t - e;
                    guide = t;
                }
        if (Math.Abs(best) > Snap)
        {
            guide = null;
            return 0;
        }
        return best;
    }

    // ---- helpers --------------------------------------------------------------------------------

    static void SetSwatch(Button b, Color c)
    {
        b.BackColor = c;
        b.ForeColor = c.GetBrightness() > 0.55f ? Color.Black : Color.White;
        b.Text = ColorTranslator.ToHtml(c);
    }

    public void Dispose()
    {
        _sensorTimer.Dispose();
        _frameTimer.Dispose();
        _background.Dispose();
        _media.Dispose();
        foreach (var img in _images.Values) img.Dispose();
        _hub.Dispose();
    }

    /// <summary>The 480x480 preview surface.</summary>
    sealed class Canvas : Control
    {
        readonly LayoutEditor _owner;

        public Canvas(LayoutEditor owner)
        {
            _owner = owner;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            TabStop = true;
        }

        protected override void OnPaint(PaintEventArgs e) => _owner.PaintCanvas(e.Graphics, ClientRectangle);
        protected override void OnMouseDown(MouseEventArgs e) => _owner.MouseDownCanvas(e, ClientRectangle);
        protected override void OnMouseMove(MouseEventArgs e) => _owner.MouseMoveCanvas(e, ClientRectangle);
        protected override void OnMouseUp(MouseEventArgs e) => _owner.MouseUpCanvas();
        protected override bool IsInputKey(Keys keyData) =>
            (keyData & ~Keys.Shift) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);
    }
}

/// <summary>Starting points for the Custom layout, built from the values ticked in Settings.</summary>
internal static class Presets
{
    public static readonly string[] Names = { "Big gauge + 2 values", "One big gauge", "Two gauges", "Four cards", "Clock and value" };

    public static List<CustomBox> Build(int preset, IReadOnlyList<string> ticked)
    {
        var ids = ticked.Where(id => id != "Clock" && id != "Date").Concat(new[] { "GpuTemp", "CpuUsage", "GpuUsage", "Ram" }).Distinct().ToList();
        string M(int i) => ids[Math.Min(i, ids.Count - 1)];
        static CustomBox V(string id, BoxStyle style, float x, float y, float w, float h) =>
            new() { Kind = BoxKind.Value, Metric = id, Style = style, X = x, Y = y, W = w, H = h };

        return preset switch
        {
            1 => new() { V(M(0), BoxStyle.Arc, 0, 0, 480, 480) },
            2 => new()
            {
                V("Clock", BoxStyle.NumberOnly, 170, 48, 140, 62),
                V(M(0), BoxStyle.Arc, 28, 130, 210, 210),
                V(M(1), BoxStyle.Arc, 242, 130, 210, 210),
                V(M(2), BoxStyle.LabelAndNumber, 160, 356, 160, 72),
            },
            3 => new()
            {
                V(M(0), BoxStyle.Card, 72, 72, 164, 164),
                V(M(1), BoxStyle.Card, 244, 72, 164, 164),
                V(M(2), BoxStyle.Card, 72, 244, 164, 164),
                V(M(3), BoxStyle.Card, 244, 244, 164, 164),
            },
            4 => new()
            {
                V("Clock", BoxStyle.NumberOnly, 70, 110, 340, 150),
                V("Date", BoxStyle.NumberOnly, 140, 262, 200, 40),
                V(M(0), BoxStyle.Bar, 150, 320, 180, 100),
            },
            _ => new()
            {
                V(M(0), BoxStyle.Arc, 70, 30, 340, 340),
                V(M(1), BoxStyle.LabelAndNumber, 106, 366, 130, 70),
                V(M(2), BoxStyle.LabelAndNumber, 244, 366, 130, 70),
            },
        };
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

internal sealed class MonitorWindow : Form
{
    private const int MaxRecords = 5000;
    private const int MaxChars = 32 * 1024 * 1024;
    private const int PreviewChars = 80000;
    private static readonly Color Ink = Color.FromArgb(23, 39, 57);
    private static readonly Color Muted = Color.FromArgb(81, 101, 124);
    private static readonly Color Line = Color.FromArgb(217, 226, 236);
    private static readonly Color Paper = Color.FromArgb(244, 247, 251);
    private static readonly Color Navy = Color.FromArgb(20, 40, 61);
    private static readonly Color Blue = Color.FromArgb(32, 97, 202);
    private static readonly Color Green = Color.FromArgb(7, 122, 94);
    private static readonly Color Red = Color.FromArgb(185, 38, 48);
    private static readonly Color Amber = Color.FromArgb(164, 81, 11);
    private static readonly Color Violet = Color.FromArgb(111, 66, 175);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wp, string lp);

    private sealed class CallGrid : DataGridView
    {
        public CallGrid() { DoubleBuffered = true; }
    }

    private readonly ViewerService service = new ViewerService();
    private readonly Timer timer = new Timer { Interval = 80 };
    private readonly ToolTip hints = new ToolTip();
    // 后台只发布快照，UI 按批更新，避免热循环产生过多窗口消息。
    private readonly object gate = new object();
    private List<ApiCall> incoming = new List<ApiCall>();
    private string nextState;
    private readonly Dictionary<string, ApiCall> records = new Dictionary<string, ApiCall>();
    private readonly Queue<string> order = new Queue<string>();
    private readonly List<ApiCall> visible = new List<ApiCall>();
    private long characters;
    private int removed;
    private int mode;
    private bool updating;
    private ApiCall current;
    private ManualRequestWindow manual;
    private ReferenceWindow reference;

    private readonly Label listener = new Label();
    private readonly Label summary = new Label();
    private readonly Label empty = new Label();
    private readonly Label title = new Label();
    private readonly Label purpose = new Label();
    private readonly Label context = new Label();
    private readonly TextBox search = new TextBox();
    private readonly CheckBox follow = new CheckBox();
    private readonly CheckBox notes = new CheckBox();
    private readonly Button[] filters = new Button[3];
    private readonly CallGrid grid = new CallGrid();
    private readonly SplitContainer columns = new SplitContainer();
    private readonly SplitContainer panes = new SplitContainer();
    private readonly RichTextBox request = new RichTextBox();
    private readonly RichTextBox response = new RichTextBox();
    private readonly Label requestInfo = new Label();
    private readonly Label responseInfo = new Label();
    private readonly Button copyRequest = new Button();
    private readonly Button copyResponse = new Button();
    private readonly Button clear = new Button();
    private readonly Button export = new Button();
    private readonly float scale;
    private readonly Font bold;
    private readonly Font code;

    public MonitorWindow()
    {
        Text = "3D3S API 请求查看器";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9F);
        ForeColor = Ink;
        BackColor = Paper;
        using (Graphics screen = CreateGraphics()) scale = screen.DpiX / 96f;
        bold = new Font(Font, FontStyle.Bold);
        code = new Font("Consolas", 10.5f);
        Size area = Screen.FromControl(this).WorkingArea.Size;
        MinimumSize = new Size(Math.Min(Px(1000), area.Width), Math.Min(Px(650), area.Height));
        Size = new Size(Math.Min(Px(1370), area.Width), Math.Min(Px(820), area.Height));

        SuspendLayout();
        columns.Dock = DockStyle.Fill;
        columns.SplitterWidth = Px(7);
        columns.BackColor = Line;
        columns.Panel1.BackColor = Color.White;
        columns.Panel2.BackColor = Paper;
        columns.Panel2.Padding = new Padding(Px(10), 0, Px(12), Px(12));
        BuildList();
        BuildDetails();
        Controls.Add(columns);
        Controls.Add(Header());
        ResumeLayout(true);

        columns.SplitterDistance = (int)(columns.Width * 0.58);
        columns.Panel1MinSize = Math.Min(Px(524), columns.SplitterDistance);
        columns.Panel2MinSize = Math.Min(Px(360), columns.Panel2.Width);
        panes.SplitterDistance = (int)(panes.Height * 0.42);
        panes.Panel1MinSize = Math.Min(Px(90), panes.SplitterDistance);
        panes.Panel2MinSize = Math.Min(Px(90), panes.Panel2.Height);
        RefreshList();
        timer.Tick += delegate { Drain(); };
    }

    private int Px(int value) { return (int)Math.Round(value * scale); }

    private void Caption(Label label, string text, DockStyle dock, int length)
    {
        label.Dock = dock;
        if (dock == DockStyle.Left || dock == DockStyle.Right) label.Width = Px(length);
        else label.Height = Px(length);
        label.AutoEllipsis = true;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.UseMnemonic = false;
        label.Text = text;
    }

    private Button ActionButton(Button button, string text, int width, Action click)
    {
        button.Text = text;
        button.Dock = DockStyle.Right;
        button.Width = Px(width);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = Line;
        button.BackColor = Color.White;
        button.ForeColor = Blue;
        button.Cursor = Cursors.Hand;
        button.Click += delegate { click(); };
        return button;
    }

    private Control Header()
    {
        var header = new Panel {
            Dock = DockStyle.Top, Height = Px(80), BackColor = Navy,
            Padding = new Padding(Px(19), Px(9), Px(17), Px(9))
        };
        var heading = new Label { ForeColor = Color.White, Font = new Font(Font.FontFamily, 15, FontStyle.Bold) };
        Caption(heading, Text, DockStyle.Top, 36);
        Caption(listener, "准备监听", DockStyle.Fill, 0);
        listener.ForeColor = Color.FromArgb(174, 206, 231);
        header.Controls.Add(listener);
        header.Controls.Add(heading);

        var actions = new Panel { Dock = DockStyle.Right, Width = Px(380), Padding = new Padding(0, Px(13), 0, Px(13)) };
        var compose = ActionButton(new Button(), "手写请求", 100, OpenManual);
        var formats = ActionButton(new Button(), "格式参考", 92, OpenReference);
        ActionButton(export, "导出日志", 92, ExportSession);
        ActionButton(clear, "清空", 72, ClearSession);
        foreach (var button in new[] { compose, formats, export, clear })
        {
            button.BackColor = Color.FromArgb(37, 61, 86);
            button.ForeColor = Color.White;
            button.FlatAppearance.BorderColor = Color.FromArgb(67, 91, 116);
            actions.Controls.Add(button);
            if (button != clear) actions.Controls.Add(new Panel { Dock = DockStyle.Right, Width = Px(8) });
        }
        compose.BackColor = compose.FlatAppearance.BorderColor = Blue;
        hints.SetToolTip(compose, "在本机发送只读查询");
        hints.SetToolTip(export, "导出列表保留的全部记录，含筛选隐藏的记录");
        hints.SetToolTip(clear, "清空本次会话列表");
        header.Controls.Add(actions);
        return header;
    }

    private void BuildList()
    {
        var bar = new Panel {
            Dock = DockStyle.Top, Height = Px(56),
            Padding = new Padding(Px(12), Px(12), Px(10), Px(12))
        };
        var box = new Panel { Dock = DockStyle.Fill, BackColor = Paper, Padding = new Padding(Px(10), Px(7), 0, 0) };
        search.Dock = DockStyle.Fill;
        search.BorderStyle = BorderStyle.None;
        search.BackColor = Paper;
        search.HandleCreated += delegate { SendMessage(search.Handle, 0x1501, (IntPtr)1, "搜索接口、作用、来源或模型"); };
        search.TextChanged += delegate { RefreshList(); };
        search.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Escape) { search.Clear(); e.SuppressKeyPress = true; }
        };
        var reset = ActionButton(new Button(), "×", 28, delegate { search.Clear(); search.Focus(); });
        reset.FlatAppearance.BorderSize = 0;
        reset.BackColor = Paper;
        reset.ForeColor = Muted;
        reset.AccessibleName = "清除搜索";
        reset.Visible = false;
        search.TextChanged += delegate { reset.Visible = search.TextLength > 0; };
        box.Controls.Add(search);
        bar.Controls.Add(box);
        bar.Controls.Add(reset);
        bar.Controls.Add(new Panel { Dock = DockStyle.Right, Width = Px(10) });

        var labels = new[] { "全部", "仅失败", "仅修改" };
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            filters[i] = ActionButton(new Button(), labels[i], i == 0 ? 52 : 66, delegate {
                mode = index;
                RefreshList();
            });
            bar.Controls.Add(filters[i]);
        }
        hints.SetToolTip(filters[2], "显示分类为修改或保存的记录");
        follow.Dock = DockStyle.Right;
        follow.Width = Px(98);
        follow.Padding = new Padding(Px(12), 0, 0, 0);
        follow.Text = "跟随最新";
        follow.Checked = true;
        follow.CheckedChanged += delegate { if (follow.Checked) RefreshList(); };
        hints.SetToolTip(follow, "手动选择其他行时暂停跟随，重新勾选可跳回最新记录");
        bar.Controls.Add(follow);

        ConfigureGrid();
        Caption(empty, "", DockStyle.None, 0);
        grid.SizeChanged += delegate {
            empty.Bounds = new Rectangle(0, grid.ColumnHeadersHeight, grid.Width,
                Math.Max(0, grid.Height - grid.ColumnHeadersHeight));
        };
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.ForeColor = Muted;
        empty.BackColor = Color.White;
        empty.Margin = new Padding(0);
        grid.Controls.Add(empty);
        empty.SendToBack();

        Caption(summary, "", DockStyle.Bottom, 34);
        summary.ForeColor = Muted;
        summary.Padding = new Padding(Px(12), 0, 0, 0);
        summary.BackColor = Paper;
        columns.Panel1.Controls.Add(grid);
        columns.Panel1.Controls.Add(bar);
        columns.Panel1.Controls.Add(summary);
    }

    private void ConfigureGrid()
    {
        grid.Dock = DockStyle.Fill;
        grid.VirtualMode = true;
        grid.BackgroundColor = Color.White;
        grid.BorderStyle = BorderStyle.None;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Paper;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = Px(34);
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Color.FromArgb(233, 238, 244);
        grid.RowTemplate.Height = Px(35);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(223, 237, 255);
        grid.DefaultCellStyle.SelectionForeColor = Ink;
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        string[] headers = { "时间", "来源", "分类", "接口", "作用", "耗时", "状态" };
        int[] widths = { 76, 54, 48, 0, 0, 68, 62 };
        for (int i = 0; i < headers.Length; i++)
        {
            var col = new DataGridViewTextBoxColumn {
                HeaderText = headers[i], SortMode = DataGridViewColumnSortMode.NotSortable
            };
            if (widths[i] == 0)
            {
                col.MinimumWidth = Px(78);
                col.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                col.FillWeight = i == 3 ? 52 : 48;
                col.DefaultCellStyle.Alignment = col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
                col.DefaultCellStyle.Padding = col.HeaderCell.Style.Padding = new Padding(Px(6), 0, 0, 0);
            }
            else col.Width = Px(widths[i]);
            grid.Columns.Add(col);
        }
        grid.CellValueNeeded += delegate(object sender, DataGridViewCellValueEventArgs e) {
            if (e.RowIndex < 0 || e.RowIndex >= visible.Count) return;
            ApiCall call = visible[e.RowIndex];
            switch (e.ColumnIndex)
            {
                case 0: e.Value = call.Time.ToString("HH:mm:ss"); break;
                case 1: e.Value = call.Source; break;
                case 2: e.Value = call.Method; break;
                case 3: e.Value = call.Path; break;
                case 4: e.Value = call.Purpose; break;
                case 5: e.Value = Elapsed(call); break;
                case 6: e.Value = call.Status; break;
            }
        };
        grid.CellFormatting += FormatCell;
        grid.Scroll += delegate(object sender, ScrollEventArgs e) {
            if (!updating && e.ScrollOrientation == ScrollOrientation.VerticalScroll && e.NewValue > 0)
                follow.Checked = false;
        };
        grid.CurrentCellChanged += delegate {
            if (updating || grid.CurrentRow == null) return;
            int row = grid.CurrentRow.Index;
            if (row >= visible.Count) return;
            if (row != 0) follow.Checked = false;
            ShowCall(visible[row]);
        };
    }

    private static string Elapsed(ApiCall call)
    {
        if (!call.ElapsedMilliseconds.HasValue) return "—";
        long ms = call.ElapsedMilliseconds.Value;
        return ms < 1000 ? ms + " ms" : (ms / 1000.0).ToString("0.##") + " s";
    }

    private void FormatCell(object sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= visible.Count) return;
        ApiCall c = visible[e.RowIndex];
        Color color = Ink;
        if (c.IsError) e.CellStyle.BackColor = Color.FromArgb(255, 245, 245);
        switch (e.ColumnIndex)
        {
            case 0: case 5: color = Muted; break;
            case 1:
                color = c.Source == "COM" ? Violet : c.Source == "API" ? Blue :
                    c.Source == ".NET" ? Green : c.Source == "手写" ? Amber : Muted;
                e.CellStyle.Font = bold;
                break;
            case 2:
                if (IsWrite(c)) color = Amber;
                break;
            case 6:
                color = c.IsError ? Red : c.IsPending ? Blue : c.Status == "警告" ? Amber : Green;
                e.CellStyle.Font = bold;
                break;
        }
        e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = color;
    }

    private void BuildDetails()
    {
        var head = new Panel { Dock = DockStyle.Top, Height = Px(91), Padding = new Padding(Px(4), Px(5), 0, Px(7)) };
        var row = new Panel { Dock = DockStyle.Top, Height = Px(33) };
        title.Font = new Font(Font.FontFamily, 11.5f, FontStyle.Bold);
        Caption(title, "", DockStyle.Fill, 0);
        notes.Text = "中文注释";
        notes.Dock = DockStyle.Right;
        notes.Width = Px(90);
        notes.Checked = true;
        notes.CheckedChanged += delegate { ShowBodies(); };
        hints.SetToolTip(notes, "取消勾选可查看原文，复制按钮始终复制已脱敏的原文");
        row.Controls.Add(title);
        row.Controls.Add(notes);
        Caption(purpose, "", DockStyle.Top, 23);
        Caption(context, "", DockStyle.Fill, 0);
        context.ForeColor = Muted;
        head.Controls.Add(context);
        head.Controls.Add(purpose);
        head.Controls.Add(row);

        panes.Dock = DockStyle.Fill;
        panes.Orientation = Orientation.Horizontal;
        panes.SplitterWidth = Px(8);
        panes.BackColor = Paper;
        BuildPane(panes.Panel1, "请求正文", request, requestInfo, copyRequest);
        BuildPane(panes.Panel2, "响应正文", response, responseInfo, copyResponse);
        columns.Panel2.Controls.Add(panes);
        columns.Panel2.Controls.Add(head);
    }

    private void BuildPane(Panel panel, string name, RichTextBox body, Label info, Button copy)
    {
        panel.BackColor = Color.White;
        var row = new Panel { Dock = DockStyle.Top, Height = Px(43), Padding = new Padding(Px(12), Px(7), Px(8), Px(7)) };
        var heading = new Label { Font = bold };
        Caption(heading, name, DockStyle.Left, 72);
        Caption(info, "", DockStyle.Fill, 0);
        info.ForeColor = Muted;
        row.Controls.Add(info);
        row.Controls.Add(heading);
        ActionButton(copy, "复制原文", 82, delegate {
            if (current == null) return;
            string original = body == request ? current.Request : current.Response;
            try
            {
                Clipboard.SetText(original);
                copy.Text = "已复制";
            }
            catch (ExternalException)
            {
                MessageBox.Show(this, "剪贴板正被占用，请稍后再试。", "复制失败");
            }
        });
        var open=new Button();
        ActionButton(open,"全文",56,delegate {
            if (current==null) return;
            var value = body==request ? current.Request : current.Response;
            if (!String.IsNullOrEmpty(value)) new BodyWindow(current.Path+"   "+name,value).Show(this);
        });
        open.Enabled=false;
        copy.EnabledChanged+=delegate {open.Enabled=copy.Enabled;};
        hints.SetToolTip(open,"打开完整的已脱敏 JSON，支持 Ctrl+F 查找");
        row.Controls.Add(open);
        row.Controls.Add(new Panel {Dock=DockStyle.Right,Width=Px(5)});
        row.Controls.Add(copy);
        body.Dock = DockStyle.Fill;
        body.BackColor = Color.White;
        body.BorderStyle = BorderStyle.None;
        body.DetectUrls = false;
        body.ReadOnly = true;
        body.WordWrap = false;
        body.HideSelection = false;
        body.Font = code;
        body.ForeColor = Ink;
        body.ScrollBars = RichTextBoxScrollBars.Both;
        var inset = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Px(12), Px(9), 0, 0) };
        inset.Controls.Add(body);
        panel.Controls.Add(inset);
        panel.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Line });
        panel.Controls.Add(row);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        service.CallChanged += Receive;
        service.StateChanged += State;
        timer.Start();
        service.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Stop();
        service.CallChanged -= Receive;
        service.StateChanged -= State;
        service.Dispose();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            hints.Dispose();
            timer.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            bold.Dispose();
            code.Dispose();
        }
    }

    private void State(string state)
    {
        lock (gate) nextState = state;
    }

    private void Receive(ApiCall call)
    {
        lock (gate) incoming.Add(call);
    }

    private void Drain()
    {
        List<ApiCall> batch;
        string state;
        lock (gate)
        {
            state = nextState;
            nextState = null;
            batch = incoming;
            if (batch.Count > 0) incoming = new List<ApiCall>();
        }
        if (state != null)
        {
            listener.Text = "●  " + state + "     " + service.Address;
            listener.ForeColor = service.IsListening ? Color.FromArgb(132, 232, 211) : Color.FromArgb(255, 189, 151);
            hints.SetToolTip(listener, listener.Text);
        }
        if (batch.Count == 0) return;
        foreach (ApiCall call in batch)
        {
            ApiCall before;
            if (records.TryGetValue(call.Id, out before)) characters -= BodyLength(before);
            else order.Enqueue(call.Id);
            records[call.Id] = call;
            characters += BodyLength(call);
            while (records.Count > MaxRecords || characters > MaxChars)
            {
                string first = order.Dequeue();
                characters -= BodyLength(records[first]);
                records.Remove(first);
                removed++;
            }
        }
        RefreshList();
    }

    private static long BodyLength(ApiCall call)
    {
        return (long)(call.Request ?? "").Length + (call.Response ?? "").Length;
    }

    private static bool IsWrite(ApiCall c) { return c.Method == "修改" || c.Method == "保存"; }

    private static bool Includes(string value, string keyword)
    {
        return value != null && value.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private bool Matches(ApiCall c, string keyword)
    {
        if (mode == 1 && !c.IsError || mode == 2 && !IsWrite(c)) return false;
        return keyword.Length == 0 || Includes(c.Path, keyword) || Includes(c.Purpose, keyword)
            || Includes(c.Source, keyword) || Includes(c.Model, keyword) || Includes(c.Method, keyword)
            || Includes(c.Status, keyword) || (c.Pid > 0 && Includes(c.Pid.ToString(), keyword));
    }

    private void RefreshList()
    {
        string keyword = search.Text.Trim();
        int first = grid.FirstDisplayedScrollingRowIndex;
        string topId = first >= 0 && first < visible.Count ? visible[first].Id : null;
        int anchor = -1;
        int selected = -1;
        int warnings = 0;
        int failed = 0;
        int pending = 0;
        visible.Clear();
        foreach (string id in order)
        {
            ApiCall c = records[id];
            if (c.IsError) failed++;
            if (c.Status=="警告") warnings++;
            if (c.IsPending) pending++;
            if (Matches(c, keyword)) visible.Add(c);
        }
        visible.Reverse();
        if (!follow.Checked)
        {
            if (current != null) selected = visible.FindIndex(c => c.Id == current.Id);
            if (topId != null) anchor = visible.FindIndex(c => c.Id == topId);
        }
        if (selected < 0 && visible.Count != 0) selected = 0;
        updating = true;
        try
        {
            if (grid.RowCount != visible.Count) grid.RowCount = visible.Count;
            if (selected >= 0)
            {
                if (grid.CurrentCell == null || grid.CurrentCell.RowIndex != selected)
                    grid.CurrentCell = grid[0, selected];
                if (anchor >= 0 && first != anchor) grid.FirstDisplayedScrollingRowIndex = anchor;
                else if (follow.Checked && grid.FirstDisplayedScrollingRowIndex > 0)
                    grid.FirstDisplayedScrollingRowIndex = 0;
            }
            grid.Invalidate();
        }
        finally { updating = false; }
        empty.Visible = visible.Count == 0;
        empty.Text = records.Count == 0
            ? "等待第一条请求\r\n\r\n运行已接入的脚本，或点击「手写请求」发送只读查询。"
            : "没有符合条件的请求\r\n\r\n请调整筛选条件或清除搜索。";
        for (int i = 0; i < filters.Length; i++)
        {
            filters[i].BackColor = i == mode ? Blue : Color.White;
            filters[i].FlatAppearance.BorderColor = i == mode ? Blue : Line;
            filters[i].ForeColor = i == mode ? Color.White : Muted;
        }
        clear.Enabled = export.Enabled = records.Count > 0;
        clear.BackColor = export.BackColor = records.Count > 0
            ? Color.FromArgb(37, 61, 86) : Color.FromArgb(112, 134, 156);
        summary.Text = "显示 " + visible.Count + " / " + records.Count + " 条     失败 " + failed +
            "    执行中 " + pending + "     上限 5,000 条或 32M 字符" +
            (removed == 0 ? "" : "，已移除 " + removed + " 条");
        hints.SetToolTip(summary, summary.Text);
        ShowCall(selected < 0 ? null : visible[selected]);
    }

    private void ShowCall(ApiCall call)
    {
        if (current == call && title.Text.Length > 0) return;
        current = call;
        if (call == null)
        {
            title.Text = "请求详情";
            purpose.Text = "选择左侧记录，查看请求与响应。";
            context.Text = "";
        }
        else
        {
            title.Text = call.Path;
            purpose.Text = call.Source + "   /   " + call.Method + "     " + call.Purpose;
            context.Text = call.Time.ToString("HH:mm:ss.fff") + "    " + call.Status + "    " + Elapsed(call)
                + (call.Pid > 0 ? "    PID " + call.Pid : "") + "    " + call.Model;
            if (reference != null && !reference.IsDisposed) reference.Follow(call.Path);
        }
        ShowBodies();
    }

    private void ShowBodies()
    {
        Render(request, requestInfo, copyRequest, current == null ? null : current.Request, "无请求正文");
        Render(response, responseInfo, copyResponse, current == null ? null : current.Response,
            current != null && current.IsPending ? "等待响应…" : "无响应正文");
    }

    private void Render(RichTextBox body, Label info, Button copy, string raw, string placeholder)
    {
        copy.Enabled = !String.IsNullOrEmpty(raw);
        copy.Text = "复制原文";
        info.Text = "";
        body.ForeColor = Ink;
        if (!copy.Enabled)
        {
            body.ForeColor = Muted;
            body.Text = current == null ? "" : placeholder;
            return;
        }
        int end = Math.Min(raw.Length, PreviewChars);
        int lines = 0;
        for (int i = 0; i < end; i++)
            if (raw[i] == '\n' && ++lines == 2000) { end = i; break; }
        if (end < raw.Length)
        {
            if (end > 0 && Char.IsHighSurrogate(raw[end - 1])) end--;
            info.Text = "预览前段";
            info.ForeColor = Amber;
            body.Text = raw.Substring(0, end);
        }
        else
        {
            info.Text = notes.Checked ? "中文注释" : "JSON 原文";
            info.ForeColor = Muted;
            if (notes.Checked)
            {
                string annotated = LineNotes.Annotate(raw, current.Path);
                try { body.Rtf = ColorJson(annotated); }
                catch (ArgumentException) { body.Text = annotated; }
            }
            else body.Text = raw;
        }
        body.Select(0, 0);
        body.ScrollToCaret();
    }

    private static readonly Regex Token = new Regex(
        @"""(?:[^""\\]|\\.)*""|//[^\r\n]*|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?|true|false|null",
        RegexOptions.CultureInvariant);

    private static string ColorJson(string text)
    {
        var rtf = new StringBuilder(@"{\rtf1\ansi\uc1{\fonttbl{\f0 Consolas;}}" +
            @"{\colortbl;\red23\green39\blue57;\red26\green79\blue172;\red120\green57\blue160;" +
            @"\red5\green117\blue87;\red92\green117\blue136;}\f0\fs21\cf1 ");
        int offset = 0;
        foreach (Match match in Token.Matches(text))
        {
            AppendRtf(rtf, text, offset, match.Index);
            offset = match.Index + match.Length;
            char initial = text[match.Index];
            int next = offset;
            while (next < text.Length && Char.IsWhiteSpace(text[next])) next++;
            int color = initial == '/' ? 5 : initial != '"' ? 3 :
                next < text.Length && text[next] == ':' ? 2 : 4;
            rtf.Append(@"\cf").Append(color).Append(' ');
            AppendRtf(rtf, text, match.Index, offset);
            rtf.Append(@"\cf1 ");
        }
        AppendRtf(rtf, text, offset, text.Length);
        return rtf.Append('}').ToString();
    }

    private static void AppendRtf(StringBuilder output, string text, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            char c = text[i];
            if (c == '\n') output.Append(@"\par ");
            else if (c == '\t') output.Append(@"\tab ");
            else if (c == '{' || c == '}' || c == '\\') output.Append('\\').Append(c);
            else if (c > 126) output.Append(@"\u").Append((short)c).Append('?');
            else if (c >= 32) output.Append(c);
        }
    }

    private void OpenManual()
    {
        if (manual == null || manual.IsDisposed)
        {
            manual = new ManualRequestWindow(service);
            manual.Show(this);
        }
        else manual.Activate();
    }

    private void OpenReference()
    {
        if (reference == null || reference.IsDisposed)
        {
            reference = new ReferenceWindow();
            reference.Show(this);
        }
        else reference.Activate();
        if (current != null) reference.Follow(current.Path);
    }

    private void ClearSession()
    {
        if (MessageBox.Show(this, "清空本次会话的全部记录？筛选隐藏的记录也会清空。", "清空记录",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        lock (gate) incoming.Clear();
        order.Clear();
        records.Clear();
        characters = removed = mode = 0;
        search.Clear();
        follow.Checked = true;
        RefreshList();
    }

    private void ExportSession()
    {
        using (var dialog = new SaveFileDialog {
            Title = "导出本次会话的全部记录", Filter = "JSON 文件 (*.json)|*.json",
            FileName = "3D3S_API_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json",
            DefaultExt = "json", RestoreDirectory = true
        })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                Drain();
                service.Export(dialog.FileName, order.Select(id => records[id]).ToArray());
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}

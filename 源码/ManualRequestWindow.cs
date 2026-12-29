using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class ManualRequestWindow : Form
{
    private readonly ViewerService service;
    private readonly ComboBox method = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox arguments = JsonBox(false);
    private readonly TextBox response = JsonBox(true);
    private readonly Label hint = Caption("");
    private readonly Label status = Caption("GetStatus 仅读状态。其余查询首次接入时可能加载插件。");
    private readonly Button send = new Button { Dock = DockStyle.Fill, Text = "发送查询", FlatStyle = FlatStyle.Flat,
        ForeColor = Color.White, BackColor = Color.FromArgb(32, 97, 202) };
    private readonly Button copy = new Button { Dock = DockStyle.Fill, Text = "复制结果", Enabled = false };

    private static TextBox JsonBox(bool readOnly)
    {
        return new TextBox { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true,
            WordWrap = false, ScrollBars = ScrollBars.Both, ReadOnly = readOnly, MaxLength = 0,
            BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, Font = new Font("Consolas", 10F) };
    }

    private static Label Caption(string text)
    {
        return new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    }

    public ManualRequestWindow(ViewerService service)
    {
        this.service = service;
        Text = "手写 3D3S 请求";
        Font = new Font("Microsoft YaHei UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(660, 510);
        MinimumSize = new Size(570, 435);
        BackColor = Color.FromArgb(246, 248, 251);
        ForeColor = Color.FromArgb(23, 39, 57);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 8 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
        foreach (int height in new[] { 28, 34, 46 })
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 70));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

        layout.Controls.Add(Caption("只读方法　·　查询当前活动图，切换方法会重置参数"), 0, 0);
        layout.Controls.Add(method, 0, 1);
        layout.Controls.Add(hint, 0, 2);
        layout.Controls.Add(arguments, 0, 3);
        layout.Controls.Add(Caption("可选参数 pid 为 AutoCAD 进程号（正整数）。"), 0, 4);
        layout.Controls.Add(send, 1, 4);
        layout.Controls.Add(Caption("上次查询结果（JSON）"), 0, 5);
        layout.Controls.Add(response, 0, 6);
        layout.Controls.Add(status, 0, 7);
        layout.Controls.Add(copy, 1, 7);
        foreach (int row in new[] { 0, 1, 2, 3, 5, 6 })
            layout.SetColumnSpan(layout.GetControlFromPosition(0, row), 2);
        Controls.Add(layout);

        arguments.AccessibleName = "请求参数 JSON";
        response.AccessibleName = "查询响应 JSON";
        send.FlatAppearance.BorderSize = 0;
        method.Items.AddRange(ReferenceWindow.Queries);
        method.SelectedIndexChanged += (sender, args) =>
        {
            var query = (ReferenceWindow.Query)method.SelectedItem;
            arguments.Text = query.Example;
            hint.Text = "请求参数（JSON）　" + query.Description;
        };
        method.SelectedIndex = 0;
        send.Click += async (sender, args) => await SendRequest();
        copy.Click += (sender, args) =>
        {
            try { Clipboard.SetText(response.Text); }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                status.Text = "剪贴板正被占用，请稍后重试。";
            }
        };
    }

    private async Task SendRequest()
    {
        var query = (ReferenceWindow.Query)method.SelectedItem;
        send.Enabled = method.Enabled = copy.Enabled = false;
        arguments.ReadOnly = true;
        response.Clear();
        status.AutoEllipsis = true;
        status.ForeColor = ForeColor;
        status.Text = "正在查询 " + query.Name + "…";
        try
        {
            var call = await service.SendManualAsync(query.Name, arguments.Text);
            if (IsDisposed) return;
            response.Text = call.Response;
            copy.Enabled = response.TextLength > 0;
            status.ForeColor = call.IsError ? Color.Firebrick : ForeColor;
            status.Text = query.Name + "  ·  " + call.Status;
            if (call.ElapsedMilliseconds.HasValue)
                status.Text += "   " + call.ElapsedMilliseconds.Value + " ms";
            if (call.Pid>0) status.Text+="   PID "+call.Pid;
            if (!String.IsNullOrEmpty(call.Model)) status.Text+="   "+call.Model;
        }
        catch (Exception)
        {
            if (IsDisposed) return;
            status.ForeColor = Color.Firebrick;
            status.Text = "查询异常，请核对主窗口记录和接入状态。";
        }
        finally
        {
            if (!IsDisposed)
            {
                send.Enabled = method.Enabled = true;
                arguments.ReadOnly = false;
            }
        }
    }
}

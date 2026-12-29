using System;
using System.Drawing;
using System.Windows.Forms;
using System.Collections.Generic;

internal sealed class BodyWindow : Form
{
    private readonly TextBox search = new TextBox { Dock = DockStyle.Fill };
    private readonly RichTextBox data = new RichTextBox {
        Dock=DockStyle.Fill, BackColor=Color.White, ReadOnly=true, WordWrap=false,
        BorderStyle=BorderStyle.None, HideSelection=false, DetectUrls=false, MaxLength=0,
        Font=new Font("Consolas",10.5f), ScrollBars=RichTextBoxScrollBars.Both
    };
    private readonly Label state = new Label { Dock=DockStyle.Bottom, Height=32, TextAlign=ContentAlignment.MiddleLeft, ForeColor=Color.FromArgb(85,103,124) };
    private readonly string snapshot;
    private readonly List<int> matches=new List<int>();
    private int hits;
    private int number;

    internal BodyWindow(string title, string content)
    {
        Text = title + "　全文";
        Font = new Font("Microsoft YaHei UI", 9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(880,640);
        MinimumSize = new Size(560,360);
        Padding = new Padding(14,14,14,4);
        BackColor=Color.FromArgb(244,248,251);
        var tools=new TableLayoutPanel { Dock=DockStyle.Top,Height=40,RowCount=1,ColumnCount=4 };
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,62));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,90));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,90));
        tools.Controls.Add(new Label {Text="查找",Dock=DockStyle.Fill,Padding=new Padding(0,4,0,0)},0,0);
        tools.Controls.Add(search,1,0);
        var prev=new Button {Text="上一个",Dock=DockStyle.Top,Height=28};
        var next=new Button {Text="下一个",Dock=DockStyle.Top,Height=28};
        tools.Controls.Add(prev,2,0);tools.Controls.Add(next,3,0);
        Controls.Add(data);Controls.Add(state);Controls.Add(tools);
        data.AccessibleName=title;
        search.AccessibleName="查找正文";
        // 只在用户打开快照时展开大型 JSON，新的请求到达时不改变阅读位置。
        data.Text=(content.Length>650000 && content.IndexOf('\n')<0)?ViewerJson.Indent(content):content;
        // RichEdit 的选择位置使用单个换行，创建句柄前 Text 可能仍保留 CRLF。
        snapshot=data.Text.Replace("\r\n","\n").Replace('\r','\n');
        state.Text="已脱敏的 JSON 全文，共 "+snapshot.Length.ToString("N0")+" 个字符。Ctrl+F 查找，F3 继续。";
        KeyPreview=true;
        KeyDown+=delegate(object sender,KeyEventArgs e) {
            if (e.Control && e.KeyCode==Keys.F) { search.Focus();search.SelectAll(); }
            else if (e.KeyCode==Keys.F3 || (e.KeyCode==Keys.Enter && search.Focused)) FindText(e.Shift);
            else if (e.KeyCode==Keys.Escape) Close();
            else return;
            e.SuppressKeyPress=true;
        };
        search.TextChanged+=delegate {matches.Clear();hits=0;number=0;state.Text="按 Enter 查找，可输入编号或字段名。";};
        prev.Click+=delegate { FindText(true); };
        next.Click+=delegate { FindText(false); };
        Shown+=delegate {search.Focus();};
    }

    private void FindText(bool reverse)
    {
        string key=search.Text;
        if (key.Length==0) {search.Focus();return;}
        if (hits==0)
        {
            int index=0;
            while ((index=snapshot.IndexOf(key,index,StringComparison.OrdinalIgnoreCase))>=0)
            {
                matches.Add(index);
                index+=key.Length;
            }
            hits=matches.Count;
            if (hits==0) {state.Text="没有找到匹配内容。";return;}
        }
        number = reverse ? (number<=1?hits:number-1) : (number>=hits?1:number+1);
        int pos=matches[number-1];
        data.Select(pos,key.Length);data.ScrollToCaret();
        state.Text="第 "+number.ToString("N0")+" / "+hits.ToString("N0")+" 处匹配　已脱敏的 JSON 全文";
    }
}

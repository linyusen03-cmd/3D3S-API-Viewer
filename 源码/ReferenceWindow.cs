using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class ReferenceWindow : Form
{
    internal sealed class Query
    {
        internal readonly string Name, Description, Detail, Example;

        internal Query(string name, string description, string detail, string example = "{}")
        {
            Name = name;
            Description = description;
            Detail = detail;
            Example = example;
        }

        public override string ToString()
        {
            return Name + "    " + Description;
        }
    }

    internal static readonly Query[] Queries = {
        new Query("GetStatus", "检查 AutoCAD 活动图状态。", "查看器通过 COM 读取活动图状态。saved 表示是否已保存，dbmod 是图形修改标志，readonly 表示只读状态，cmdactive 是活动命令标志，entities 按实体类型计数。"),
        new Query("GetModelSummary", "统计节点、杆件、板和工况数量。", "查看器汇总四组原厂 ID 列表。nodeCount、unitCount、boardCount 和 loadCaseCount 分别是节点、杆件、板和工况的数量。"),
        new Query("GetAllNodeId", "列出节点 ID。", "返回节点 ID 数组。将其中一个编号填入 GetNode 的 id。"),
        new Query("GetAllUnitId", "列出杆件 ID。", "返回杆件 ID 数组。将其中一个编号填入 GetUnit 的 id。"),
        new Query("GetAllBoardId", "列出板 ID。", "返回板 ID 数组。空数组表示本次查询未列出板。"),
        new Query("GetAllLoadCaseId", "列出荷载工况 ID。", "返回荷载工况 ID 数组，可能包含 0。请按实际 ID 查询，编号可以间断。"),
        new Query("GetNode", "id 为正整数，请先用 GetAllNodeId 查节点编号。", "point 是节点坐标，restraint 给出约束，loadIDs 列出关联荷载。Type1～3 对应平移约束，TypeR1～R3 对应转动约束。", "{\"id\": 1}"),
        new Query("GetUnit", "id 为正整数，请先用 GetAllUnitId 查杆件编号。", "i、j 是两端节点 ID，start、end 是端点坐标。section 为截面，material_id 为材料 ID，loadIDs 为关联荷载 ID。", "{\"id\": 1}"),
        new Query("GetLoadCase", "id 为非负整数，请先用 GetAllLoadCaseId 查工况编号。", "ID 为工况号，Type 为工况类型，Name 为名称，SelfWeight 为自重系数。", "{\"id\": 0}")
    };

    private const int ComEntries = 4;
    private static readonly string[,] Steps = {
        { "ConnectWorkflow", "当前模型读取", "一次普通读取的总体状态。statusOnly 表示仅检查窗口与图元，full 表示向脚本调用者输出详细记录。整体耗时包含子调用，请勿累计两次。" },
        { "EnsureEntry", "检查接入入口", "核对当前进程已有的命令。普通窗口需要时会通过 NETLOAD 加载本机已校验的接入模块。" },
        { "PostCommand", "激活接口", "向已核对的活动图发出固定的接入命令，等待目标进程建立消息连接。仅此项成功不能证明已经取得模型数据。" },
        { "Validate", "核对读取结果", "核对读取前后的状态及图元，按图元句柄检查节点、杆件编号，并对照每根杆件的端点坐标。" },
        { "RUN", "运行试验", "V2 试验总体状态。耗时已经涵盖各子步骤，不能与子步骤相加。" },
        { "OPEN", "启动试验窗口", "使用独立引导图启动程序、绑定新进程，再打开试验副本。返回确认的进程号。" },
        { "Save", "保存副本", "仅记录自动化脚本对试验副本的保存与状态检查。" },
        { "REOPEN", "重开验证", "重新打开试验副本，核对图元和风压。replace 表示本步是否采用已调整的中间文件。" },
        { "NETLOAD", "加载插件", "通过 AutoCAD 加载 .NET 模块。pid 是目标进程号，secureload 为加载安全设置。" },
        { "SCAN", "读取模型快照", "记录节点 node、杆件 unit、荷载组合 combos 和杆件荷载 unitload。记录中的 id 表示荷载记录编号时，具体荷载位于 load。" },
        { "GRID", "调整柱距", "移动节点并更新面板。spacing 中 moved 为移动的节点数，panels 为面板数。" },
        { "TUBES", "更换管截面", "修改目标杆件截面并读回。section 记录的 data 是改过的杆件 ID。" },
        { "WIND", "修改风荷载", "编辑杆件荷载并读回。line 中 m_iGkNo 是工况号，m_iDire 是方向代码，m_dP1、m_dP2 是两端荷载值。" },
        { "SYNC", "更新模型", "检查节点重合与杆件重复连接，再更新模型并重生成图形。" },
        { "SOLVE", "执行分析", "调用默认计算。return 表示调用已返回。可结合 META 和 BASE 核对结果。" },
        { "META", "读取工况与组合", "gk 中 ncase、ncombo 是工况数和组合数。no 是工况号数组，count 和 comb 分别给出各工况、各组合下的结果组数。" },
        { "BASE", "读取支座反力", "reaction 中 source 区分工况和组合，option 为取值选项，no 和 seq 为编号与组内序号，nid 是节点 ID。核对 ok 和 force 的六个分量。当前试件的原始数组依次为三个力 (N) 和三个弯矩 (N·m)，与报告解析后的 kN 和 kN·m 区分。" },
        { "CHECK", "执行构件验算", "调用原厂验算。return 表示调用返回。逐杆数据见 READ 和原厂验算报告。" },
        { "READ", "读取验算结果", "check 中 uid 是杆件 ID，RslStg 是强度结果数组。脚本用末项与 CHK 核对。unavailable 记录的是接口未返回结果的杆件 ID。" },
        { "REPORT", "生成验算报告", "调用原厂报告功能。报告文件的新旧和内容由 PARSE 另行检查。" },
        { "PARSE", "解析并核对结果", "读取本次 CHK、DOCX 和基础反力文件。首次解析返回 summary 汇总、members 逐杆记录和 supports 支座反力，保存后再以 verified 复核文件一致性。可用全文查找定位单元号。" },
        { "PRESSURE", "更新风压", "模板调整风压参数。templatePlan 是脚本计划，实际值以读回记录为准。" },
        { "QSAVE", "保存当前图纸", "脚本执行快速保存并核对已保存状态及 DBMOD 修改标志。" }
    };

    private readonly ComboBox topics = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 15 };
    private readonly TextBox contents = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        BackColor = Color.White, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle };
    private string current;

    public ReferenceWindow()
    {
        Text = "3D3S 格式参考";
        Font = new Font("Microsoft YaHei UI", 9.5F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(510, 400);
        MinimumSize = new Size(440, 320);
        BackColor = Color.FromArgb(246, 248, 251);
        ForeColor = Color.FromArgb(23, 39, 57);
        Padding = new Padding(12);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = "选择条目可固定显示，选回第一项可继续跟随主窗口。", Dock = DockStyle.Fill }, 0, 0);
        layout.Controls.Add(topics, 0, 1);
        layout.Controls.Add(contents, 0, 2);
        Controls.Add(layout);
        contents.AccessibleName = "格式示例与字段说明";
        topics.Items.Add("跟随当前请求");
        foreach (var query in Queries)
            topics.Items.Add("手写  ·  " + query);
        topics.Items.Add("API  ·  原厂连接与结束");
        for (int i = 0; i < Steps.GetLength(0); i++)
            topics.Items.Add((i<ComEntries?"COM    ":"V2    ") + Steps[i, 0] + "    " + Steps[i, 1]);
        topics.SelectedIndexChanged += (sender, args) => ShowTopic();
        topics.SelectedIndex = 0;
    }

    public void Follow(string path)
    {
        current = ShortName(path);
        if (topics.SelectedIndex == 0) ShowTopic();
    }

    internal static string ShortName(string path)
    {
        var name = (path ?? "").Trim().TrimEnd('(', ')');
        name = name.Substring(name.LastIndexOfAny(new[] { '.', '/', '\\' }) + 1);
        return name.StartsWith("CXTR", StringComparison.OrdinalIgnoreCase) ? name.Substring(4) : name;
    }

    private void ShowTopic()
    {
        int selected = topics.SelectedIndex;
        if (selected == 0)
        {
            selected = 1;
            while (selected < topics.Items.Count)
            {
                string key = selected <= Queries.Length ? Queries[selected - 1].Name :
                    selected == Queries.Length + 1 ? "Connect3d3s" : Steps[selected - Queries.Length - 2, 0];
                if (String.Equals(current, key, StringComparison.OrdinalIgnoreCase)) break;
                selected++;
            }
            if (current == "Finish") selected = Queries.Length + 1;
            if (selected >= topics.Items.Count)
            {
                contents.Text = "选择主窗口中的查询或 V2 记录，查看对应的字段说明。也可以从上方列表选择条目。\r\n\r\n手写请求只接受列表中的九个只读方法。其他操作由接入脚本记录。";
                return;
            }
        }
        if (selected <= Queries.Length)
        {
            var query = Queries[selected - 1];
            string source = selected <= 2 ? "查看器查询" : "原厂 API  ·  查看器封装为只读查询";
            contents.Text = source + "\r\n\r\n" + query.Name + "    " + query.Description +
                "\r\n\r\n手写参数示例\r\n" + query.Example +
                "\r\n\r\n可选参数 pid 为 AutoCAD 进程号（正整数）。示例中的编号请换成当前模型的实际值。" +
                "\r\n\r\n成功时显示查询结果，失败时查看 error。除 GetStatus 外，查询会调用原厂接口，首次接入可能加载插件。\r\n\r\n" + query.Detail;
        }
        else if (selected == Queries.Length + 1)
        {
            contents.Text = "原厂 API  ·  仅记录\r\n\r\nConnect3d3s 建立连接，connected 表示是否已连接，pid 是目标进程号。\r\n\r\nFinish 结束接口会话，finished 记录返回值。";
        }
        else
        {
            int i = selected - Queries.Length - 2;
            contents.Text = (i<ComEntries?"普通接入":"V2 自动化步骤") + "    仅记录\r\n\r\n" + Steps[i, 0] + "    " + Steps[i, 1] +
                "\r\n\r\n" + Steps[i, 2] + (i<ComEntries ? "" : "\r\n\r\nV2 步骤名由脚本定义。插件命令的记录中，command 是命令名，counts 按类别计数，records 内每项用 kind 标明类别，用 data 存放内容。");
        }
        contents.Select(0, 0);
        contents.ScrollToCaret();
    }
}

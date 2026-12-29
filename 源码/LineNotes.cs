using System;
using System.Collections.Generic;
using System.Text;

// 仅标注已排版的 JSON。保留原换行和缩进，复制与导出直接使用 ApiCall 原文。
internal static class LineNotes
{
    private static readonly Dictionary<string, string> Fields = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        { "method", "查询方法" }, { "arguments", "查询参数" }, { "pid", "目标进程号" },
        { "model", "图纸文件名" }, { "ok", "本次调用是否成功" }, { "error", "失败原因" },
        { "message", "返回消息" }, { "data", "返回数据" }, { "status", "执行状态" },
        { "saved", "图纸是否已保存" }, { "dbmod", "图形修改标志，0 表示无待保存修改" },
        { "readonly", "图纸是否只读" }, { "cmdactive", "活动命令标志，0 表示无活动命令" },
        { "entities", "按实体类型统计数量" }, { "MyNode", "节点实体数" }, { "MyUnit", "杆件实体数" },
        { "before", "接入前图纸状态" }, { "after", "接入后图纸状态" }, { "summary", "汇总信息" },
        { "entry", "接入命令" }, { "stage", "读取阶段" }, { "connected", "连接成功标志或已连接的进程号" },
        { "finished", "原厂接口结束标志" }, { "queue_idle", "消息队列是否空闲" },
        { "node_ids", "节点 ID 列表" }, { "unit_ids", "杆件 ID 列表" },
        { "board_ids", "板 ID 列表" }, { "load_case_ids", "荷载工况 ID 列表" },
        { "nodeCount", "节点数量" }, { "unitCount", "杆件数量" }, { "boardCount", "板数量" },
        { "loadCaseCount", "荷载工况数量" }, { "load_cases", "荷载工况明细" },
        { "ID", "对象编号" }, { "id", "查询对象编号" }, { "Name", "名称" }, { "Type", "类型" },
        { "node", "节点" }, { "unit", "杆件" }, { "load_case", "荷载工况" },
        { "point", "节点坐标" }, { "X", "X 坐标" }, { "Y", "Y 坐标" }, { "Z", "Z 坐标" },
        { "i", "起点节点 ID" }, { "j", "终点节点 ID" }, { "start", "起点坐标" }, { "end", "终点坐标" },
        { "section", "截面" }, { "material_id", "材料 ID" }, { "loadIDs", "关联荷载 ID" },
        { "SelfWeight", "自重系数" }, { "restraint", "节点约束" },
        { "statusOnly", "仅检查状态" }, { "full", "向脚本返回完整明细" },
        { "members", "逐杆验算明细" }, { "supports", "支座反力明细" }, { "verified", "已通过本步骤核对" },
        { "replace", "采用调整后的中间文件" }, { "seconds", "耗时（秒）" },
        { "warning", "需要进一步核对的情况" }, { "partial", "中断前的部分结果" },
        { "exception", "异常类型" }, { "reason", "原因" }, { "truncated", "数据是否截断" },
        { "originalBytes", "截断前的事件字节数" }, { "templatePlan", "脚本预设的修改计划" },
        { "horizontalSpacingMm", "水平间距（毫米）" }, { "expectedCount", "计划修改的杆件数" },
        { "fromId", "原截面 ID" }, { "toId", "目标截面 ID" }, { "lineLoad", "线荷载" },
        { "pressure", "风压" }, { "from", "原值" }, { "to", "计划值" },
        { "command", "脚本调用的命令" }, { "secureload", "AutoCAD 加载安全设置" },
        { "counts", "按记录类别统计数量" }, { "records", "本次记录明细" }, { "kind", "记录类别" },
        { "begin", "开始执行" }, { "binding", "进程、模型与插件绑定" }, { "plugin", "接入模块" },
        { "complete", "步骤完成" }, { "return", "调用已返回" }, { "combos", "荷载组合" },
        { "spacing", "柱距调整记录" }, { "moved", "移动的节点数" }, { "panels", "面板数" },
        { "unitload", "杆件荷载记录" }, { "load", "杆件荷载参数" }, { "line", "修改后读回的荷载" },
        { "m_ID", "模型对象 ID" }, { "m_Position", "节点坐标" }, { "m_Restraint", "节点约束" },
        { "m_dX", "X 坐标" }, { "m_dY", "Y 坐标" }, { "m_dZ", "Z 坐标" },
        { "m_Node1", "起点节点 ID" }, { "m_Node2", "终点节点 ID" }, { "m_Material", "材料参数" },
        { "m_iMatId", "材料 ID" }, { "m_Section", "截面参数" }, { "m_secId", "截面标识" },
        { "m_iSecId", "截面 ID" }, { "m_Release", "杆端释放参数" }, { "m_OffCenter", "杆端偏心参数" },
        { "m_Calculate", "计算参数" }, { "m_Check", "验算参数" }, { "m_Show", "显示设置" },
        { "m_Load", "荷载信息" }, { "m_arrNodeLoadId", "节点荷载 ID" }, { "m_arrUnitLoadId", "杆件荷载 ID" },
        { "m_iGkNo", "荷载工况号" }, { "m_iDire", "荷载方向代码" }, { "m_iLoadType", "荷载类型代码" },
        { "m_dP1", "第一端荷载值" }, { "m_dP2", "第二端荷载值" }, { "m_bIsRelativeLength", "是否使用相对长度" },
        { "gk", "工况与组合信息" }, { "ncase", "工况数" }, { "ncombo", "组合数" },
        { "count", "各工况的结果组数" }, { "comb", "各组合的结果组数" },
        { "reaction", "支座反力记录" }, { "source", "结果来源，单工况或组合" },
        { "option", "组合取值选项" }, { "seq", "组内序号" }, { "nid", "支座节点 ID" },
        { "force", "支座反力，含六个分量" }, { "check", "杆件验算记录" },
        { "uid", "杆件 ID" }, { "NoStg", "强度控制组合号" }, { "XuStg", "强度控制情况号" },
        { "RslStg", "强度结果，脚本取末项核对强度比" }, { "RslStb2", "2 轴稳定验算结果" },
        { "RslStb3", "3 轴稳定验算结果" }, { "unavailable", "未取得接口结果的杆件" },
        { "验算总数", "汇总的杆件数" }, { "仅CHK取得", "仅从验算文件取得结果的杆件数" },
        { "控制单元", "最大比值对应的单元" }, { "反力组数", "支座反力记录数" }
    };

    static LineNotes()
    {
        foreach (string axis in new[] { "1", "2", "3", "R1", "R2", "R3" })
        {
            string direction = (axis.StartsWith("R") ? "转动" : "平移") + axis;
            Fields["Type" + axis] = Fields["m_eType" + axis] = direction + " 约束类型";
            Fields["Value" + axis] = Fields["m_dValue" + axis] = direction + " 约束值";
        }
    }

    private static string DataNote(string name)
    {
        switch (name)
        {
            case "GetAllNodeId": return "节点 ID 列表";
            case "GetAllUnitId": return "杆件 ID 列表";
            case "GetAllBoardId": return "板 ID 列表";
            case "GetAllLoadCaseId": return "荷载工况 ID 列表";
            case "GetNode": return "节点信息";
            case "GetUnit": return "杆件信息";
            case "GetLoadCase": return "荷载工况信息";
            case "GetStatus": return "活动图状态";
            case "GetModelSummary": return "模型数量汇总";
            case "Connect3d3s": return "已连接的进程号";
            case "Finish": return "接口结束结果";
            default: return "返回数据";
        }
    }

    private static string Note(string key, string method, string json, int start, int end)
    {
        if (key == "data") return DataNote(method);
        if (key == "kind")
        {
            string kind = json.Substring(start, end - start).Trim().TrimEnd(',').Trim('"');
            string description;
            if (method == "TUBES" && kind == "section") return "已更换截面的杆件";
            if (Fields.TryGetValue(kind, out description)) return "记录类别：" + description;
        }
        if (key=="pressure" && method=="PRESSURE") return "风压（kN/m²）";
        if (key=="lineLoad" && method=="WIND") return "檩条线荷载（kN/m）";
        if (method == "WIND")
        {
            if (key == "start") return "第一端荷载";
            if (key == "end") return "第二端荷载";
        }
        if (key == "id" && (method == "SCAN" || method == "WIND")) return "杆件荷载记录 ID";
        if (key == "ID" && method == "GetUnit")
            return json.LastIndexOf("\"section\"",start-1,StringComparison.Ordinal)>=0 ? "截面编号" : "杆件编号";
        if (key == "id" || key=="ID")
        {
            if (method == "GetNode") return "节点编号";
            if (method == "GetUnit") return "杆件编号";
            if (method == "GetLoadCase") return "工况编号，可为 0";
        }
        while (start < end && Char.IsWhiteSpace(json[start])) start++;
        if (key == "no") return start < end && json[start] == '[' ? "工况号列表" : "工况或组合编号";
        if (key == "section" && method == "TUBES")
            return start < end && json[start] == '{' ? "计划变更的截面" : "更换截面的杆件 ID 或本类记录数";
        string note;
        return Fields.TryGetValue(key, out note) ? note : null;
    }

    public static string Annotate(string formattedJson, string path)
    {
        if (String.IsNullOrEmpty(formattedJson)) return formattedJson ?? "";
        string method = ReferenceWindow.ShortName(path);
        var output = new StringBuilder(formattedJson.Length);
        int start = 0;
        while (start < formattedJson.Length)
        {
            int end = formattedJson.IndexOf('\n', start);
            if (end < 0) end = formattedJson.Length;
            int stop = end > start && formattedJson[end - 1] == '\r' ? end - 1 : end;
            output.Append(formattedJson, start, stop - start);
            int first = start;
            while (first < stop && Char.IsWhiteSpace(formattedJson[first])) first++;
            if (first < stop && formattedJson[first] == '"')
            {
                int quote = formattedJson.IndexOf('"', first + 1, stop - first - 1);
                if (quote > first && formattedJson[quote - 1] != '\\')
                {
                    int colon = quote + 1;
                    while (colon < stop && Char.IsWhiteSpace(formattedJson[colon])) colon++;
                    if (colon < stop && formattedJson[colon] == ':')
                    {
                        string key = formattedJson.Substring(first + 1, quote - first - 1);
                        string note = Note(key, method, formattedJson, colon + 1, stop);
                        if (note != null) output.Append("    // ").Append(note);
                    }
                }
            }
            start = Math.Min(end + 1, formattedJson.Length);
            output.Append(formattedJson, stop, start - stop);
        }
        return output.ToString();
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

internal static class ManualReader
{
    private static readonly Dictionary<string,string> Operations = new Dictionary<string,string>(StringComparer.Ordinal) {
        {"GetStatus","核对当前窗口和图元状态"},
        {"GetModelSummary","统计节点、杆件、板和工况"},
        {"GetAllNodeId","读取全部节点编号"},
        {"GetAllUnitId","读取全部杆件编号"},
        {"GetAllBoardId","读取全部板单元编号"},
        {"GetAllLoadCaseId","读取全部工况编号"},
        {"GetNode","查询节点坐标和约束"},
        {"GetUnit","查询杆件连接、截面和荷载"},
        {"GetLoadCase","查询荷载工况"}
    };

    internal static string Purpose(string method)
    {
        string name;
        return method!=null && Operations.TryGetValue(method,out name) ? name : "未知查询";
    }

    // 参数只允许由数字组成的 id、pid 字段，拒绝重复键、小数、布尔值和插入命令。
    private static readonly Regex Item = new Regex(@"^\s*""(id|pid)""\s*:\s*(0|[1-9][0-9]*)\s*\z");
    internal static Dictionary<string,object> Parameters(string method,string body)
    {
        if(method==null || !Operations.ContainsKey(method)) throw new InvalidOperationException("仅支持列出的只读查询。");
        var args = new Dictionary<string,object>(StringComparer.Ordinal);
        bool single=method=="GetUnit" || method=="GetNode" || method=="GetLoadCase";
        var s=(body??"").Trim();
        if (s.Length==0) s="{}";
        if (s.Length>4096 || !s.StartsWith("{") || !s.EndsWith("}"))
            throw new FormatException("参数应为一个 JSON 对象，例如 {\"pid\": 1234}。");
        var inside=s.Substring(1,s.Length-2).Trim();
        if(inside.Length>0) foreach(var part in inside.Split(','))
        {
            var m=Item.Match(part);
            if(!m.Success) throw new FormatException("请使用带双引号的 id 或 pid 和不加引号的整数值。");
            string key=m.Groups[1].Value;
            if(args.ContainsKey(key)) throw new FormatException("参数重复 "+key+"。");
            if(key=="id" && !single) throw new FormatException("该查询无需 id。");
            long value;
            if(!Int64.TryParse(m.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out value) ||
               (value==0 && !(key=="id" && method=="GetLoadCase")) ||
               ((key=="pid" || method=="GetLoadCase") && value>Int32.MaxValue))
                throw new FormatException(key+" 超出可用范围。");
            args.Add(key,value);
        }
        if(single && !args.ContainsKey("id")) throw new FormatException("单项查询需要参数 id。");
        return args;
    }

    private static string InstalledPython()
    {
        foreach(string entry in (Environment.GetEnvironmentVariable("PATH")??"").Split(';'))
        {
            string dir=entry.Trim().Trim('"');
            if(String.IsNullOrWhiteSpace(dir) || !Path.IsPathRooted(dir) ||
               dir.StartsWith(@"\\") || dir.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase)>=0) continue;
            string exe=Path.Combine(dir,"python.exe");
            if(File.Exists(exe)) return exe;
        }
        throw new FileNotFoundException("找不到本机 Python，请在 viewer.local.json 中指定 python.exe 的完整路径。");
    }

    internal static Dictionary<string,object> Send(string method,Dictionary<string,object> args)
    {
        string root=AppDomain.CurrentDomain.BaseDirectory;
        string settings=Path.Combine(root,"viewer.local.json");
        string script=Path.Combine(root,"接入","只读查询.py");
        if (!File.Exists(script))
            throw new InvalidOperationException("未安装本机查询适配器，请查看接入说明。");
        Dictionary<string,object> config;
        try { config=File.Exists(settings)?ViewerJson.Object(File.ReadAllText(settings,Encoding.UTF8)):new Dictionary<string,object>(); }
        catch (Exception) { throw new InvalidDataException("viewer.local.json 未能读取，请核对本机配置格式。"); }
        string python=ViewerJson.Str(config,"python");
        if(String.IsNullOrWhiteSpace(python)) python=InstalledPython();
        if(!Path.IsPathRooted(python) || python.StartsWith(@"\\") || !File.Exists(python) ||
           !String.Equals(Path.GetFileName(python),"python.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("viewer.local.json 中的 python 路径无效。");
        var si=new ProcessStartInfo {
            FileName=python,
            Arguments="-I -B -X utf8 \""+script+"\"",
            WorkingDirectory=root,
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=new UTF8Encoding(false),StandardErrorEncoding=new UTF8Encoding(false)
        };
        si.EnvironmentVariables["THREE_DS_MONITOR_TRACE"]="0";
        using(var proc=new Process {StartInfo=si})
        {
            if(!proc.Start()) throw new InvalidOperationException("无法启动只读查询。");
            Task<string> stdout=proc.StandardOutput.ReadToEndAsync();
            Task<string> stderr=proc.StandardError.ReadToEndAsync();
            string line=ViewerJson.Encode(new {method,arguments=args})+"\n";
            byte[] text=Encoding.UTF8.GetBytes(line);
            proc.StandardInput.BaseStream.Write(text,0,text.Length);
            proc.StandardInput.Close();
            // 超时或关闭窗口不强制终止 CAD 或查询进程，以便其正常执行 Finish。
            if(!proc.WaitForExit(200000))
                throw new TimeoutException("查询等待超时，请先核对 CAD 与接口状态，未自动重发。");
            Task.WaitAll(stdout,stderr);
            if (proc.ExitCode!=0 || String.IsNullOrWhiteSpace(stdout.Result))
                throw new InvalidOperationException("本机读取程序异常退出，未取得返回。请检查 Python 和接入插件。");
            try { return ViewerJson.Object(stdout.Result); }
            catch (Exception) { throw new InvalidDataException("只读适配器返回了无法解析的内容。"); }
        }
    }
}

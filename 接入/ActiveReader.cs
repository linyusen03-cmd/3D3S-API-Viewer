using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using RabbitMQ.Client;
using tj3d3sApi.Load;
using tj3d3sApi.Model;

// 只在已绑定的宿主进入原厂 API 等待后运行。stdout 保留原来的逐行结果，stderr 单独交给查看器。
internal static class Read3D3S
{
    private const string Vendor = @"C:\Tonglei Civil\3D3S Design 2024\ACAD18_X64";
    private static readonly bool TraceCalls = Environment.GetEnvironmentVariable("THREE_DS_MONITOR_TRACE") != "0";
    private static int pid;

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint owner);

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name;
            if (name == "tj3d3sApi" || name == "RabbitMQ.Client" || name == "Newtonsoft.Json")
                return Assembly.LoadFrom(Path.Combine(Vendor, name + ".dll"));
            return null;
        };
        try
        {
            bool idle = args.Length == 1 && args[0] == "--idle";
            if (!idle && (args.Length < 2 || args.Length > 4))
                throw new ArgumentException("请通过接入脚本启动。");
            CheckQueues(idle);
            if (!idle)
            {
                pid = int.Parse(args[0], CultureInfo.InvariantCulture);
                Read(args[1], args.Length > 2 ? args[2] : "", args.Length == 4 ? args[3] : null);
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.GetBaseException().Message);
            Environment.Exit(1);
            return 1;
        }
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckQueues(bool idle)
    {
        var factory = new ConnectionFactory { HostName = "127.0.0.1" };
        using (var connection = factory.CreateConnection())
        {
            foreach (var name in new[] { "To3D3S", "ToUser" })
            {
                using (var ch = connection.CreateModel())
                {
                    try
                    {
                        var info = ch.QueueDeclarePassive(name);
                        int expected = !idle && name == "To3D3S" ? 1 : 0;
                        Require(info.MessageCount == 0 && info.ConsumerCount == expected,
                            name + " ready=" + info.MessageCount + " consumers=" + info.ConsumerCount + " expected=" + expected);
                    }
                    catch (RabbitMQ.Client.Exceptions.OperationInterruptedException ex)
                    {
                        if (!idle || ex.ShutdownReason.ReplyCode != 404) throw;
                    }
                }
            }
        }
    }

    private static string Json(object value)
    {
        return JsonConvert.SerializeObject(value, new StringEnumConverter());
    }

    private static void Trace(object data)
    {
        if (!TraceCalls) return;
        try
        {
            Console.Error.WriteLine("@3D3S " + Json(data));
            Console.Error.Flush();
        }
        catch (Exception) { /* 查看器断线不得影响 Finish */ }
    }

    private static void Emit(string stage, object data)
    {
        Console.WriteLine(Json(new { stage, data }));
    }

    private static T Invoke<T>(string path, string purpose, object request, Func<T> query)
    {
        string id = Guid.NewGuid().ToString("N");
        string method = path == "Connect3d3s" || path == "Finish" ? "连接" : "读取";
        Trace(new { id, phase = "start", source = "API", method, path, purpose, pid, request, status = "执行中" });
        var sw = Stopwatch.StartNew();
        try
        {
            T result = query();
            sw.Stop();
            Trace(new { id, phase = "finish", source = "API", method, path, purpose, pid, request,
                        status = "成功", elapsedMs = sw.ElapsedMilliseconds, response = result });
            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            Trace(new { id, phase = "finish", source = "API", method, path, purpose, pid, request,
                        status = "失败", elapsedMs = sw.ElapsedMilliseconds,
                        response = new { error = ex.GetBaseException().Message } });
            throw;
        }
    }

    private static List<T> ListIds<T>(string name, string subject, Func<List<T>, bool> call)
    {
        return Invoke(name, "读取全部" + subject + "编号", new {}, () =>
        {
            var values = new List<T>();
            Require(call(values), name + " 调用失败");
            Require(values.Distinct().Count() == values.Count, subject + "编号重复");
            return values;
        });
    }

    private static object UnitById(Model m, long id)
    {
        return Invoke("GetUnit", "读取杆件 " + id + " 的端点和截面", new { id }, () =>
        {
            var u = new Unit { ID = id };
            Require(m.GetUnit(u) && u.ID == id, "读取杆件失败");
            Require(u.node1.ID > 0 && u.node2.ID > 0 && u.node1.ID != u.node2.ID &&
                    u.section.ID >= 0 && !String.IsNullOrWhiteSpace(u.section.Name) && u.material.ID >= 0,
                    "杆件 " + id + " 的端点、截面或材料编号无效，可能返回默认值。");
            return new { u.ID, i = u.node1.ID, j = u.node2.ID, start = u.node1.point, end = u.node2.point,
                         u.section, material_id = u.material.ID, u.loadIDs };
        });
    }

    private static object NodeById(Model m, long id)
    {
        return Invoke("GetNode", "读取节点 " + id + " 的坐标和约束", new { id }, () =>
        {
            var n = new Node { ID = id };
            Require(m.GetNode(n) && n.ID == id, "读取节点失败");
            return new { n.ID, n.point, n.restraint, n.loadIDs };
        });
    }

    private static object LoadCaseById(Model m, int id)
    {
        return Invoke("GetLoadCase", "读取荷载工况 " + id, new { id }, () =>
        {
            var lc = new LoadCase { ID = id };
            Require(m.GetLoadCase(ref lc) && lc.ID == id, "读取工况失败");
            return lc;
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Read(string hwnd, string method, string argument)
    {
        uint owner;
        Require(Process.GetProcessById(pid).ProcessName == "acad" &&
                GetWindowThreadProcessId(new IntPtr(long.Parse(hwnd)), out owner) != 0 && owner == pid,
                "宿主进程与窗口不一致。");
        var m = new Model { Process3d3sID = pid };
        Invoke("Connect3d3s", "连接当前 3D3S 实例", new { pid }, () => { m.Connect3d3s(); return new { connected = true, pid }; });
        try
        {
            Emit("connected", pid);
            bool all = method.Length == 0, summary = method == "GetModelSummary";
            bool needAll = all || summary;
            List<long> nodes = null, units = null, boards = null;
            List<int> cases = null;
            if (needAll || method == "GetNode" || method == "GetAllNodeId")
                nodes = ListIds<long>("GetAllNodeId", "节点", m.GetAllNodeId);
            if (needAll || method == "GetUnit" || method == "GetAllUnitId")
                units = ListIds<long>("GetAllUnitId", "杆件", m.GetAllUnitId);
            if (needAll || method == "GetAllBoardId")
                boards = ListIds<long>("GetAllBoardId", "板单元", m.GetAllBoardId);
            if (needAll || method == "GetLoadCase" || method == "GetAllLoadCaseId")
                cases = ListIds<int>("GetAllLoadCaseId", "荷载工况", m.GetAllLoadCaseId);

            if (summary)
            {
                Emit("summary", new { nodeCount = nodes.Count, unitCount = units.Count, boardCount = boards.Count, loadCaseCount = cases.Count });
                return;
            }
            if (all || method == "GetAllNodeId") Emit("node_ids", nodes);
            if (all || method == "GetAllUnitId") Emit("unit_ids", units);
            if (all || method == "GetAllBoardId") Emit("board_ids", boards);
            if (all || method == "GetAllLoadCaseId") Emit("load_case_ids", cases);
            if (all)
            {
                foreach (long id in units) Emit("unit", UnitById(m, id));
                foreach (long id in nodes) Emit("node", NodeById(m, id));
                foreach (int id in cases) Emit("load_case", LoadCaseById(m, id));
                return;
            }
            switch (method)
            {
                case "GetAllNodeId": case "GetAllUnitId": case "GetAllBoardId": case "GetAllLoadCaseId": return;
                case "GetNode":
                    long node = long.Parse(argument);
                    Require(nodes.Contains(node), "当前模型中没有该节点编号。");
                    Emit("node", NodeById(m, node)); break;
                case "GetUnit":
                    long unit = long.Parse(argument);
                    Require(units.Contains(unit), "当前模型中没有该杆件编号。");
                    Emit("unit", UnitById(m, unit)); break;
                case "GetLoadCase":
                    int load = int.Parse(argument);
                    Require(cases.Contains(load), "当前模型中没有该工况编号。");
                    Emit("load_case", LoadCaseById(m, load)); break;
                default: throw new ArgumentException("不支持的查询方法。");
            }
        }
        finally
        {
            bool ok = Invoke("Finish", "结束本次 API 等待", new {}, () => { Require(m.Finish(), "退出等待失败"); return true; });
            Emit("finished", ok);
        }
    }
}

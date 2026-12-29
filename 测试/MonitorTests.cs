using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Net;
using System.Text;

// 独立模拟数据，不打开 CAD、连接消息服务或执行手写模型查询。
internal static class MonitorTests
{
    private static void Expect(bool ok,string why)
    {
        if(!ok) throw new InvalidOperationException(why);
    }
    private static int Post(string url,string body,bool marker)
    {
        var request=(HttpWebRequest)WebRequest.Create(url);
        request.Method="POST";request.Proxy=null;request.Timeout=5000;
        request.ContentType="application/json;charset=utf-8";
        if(marker) request.Headers["X-3D3S-Monitor"]="1";
        var raw=Encoding.UTF8.GetBytes(body);
        request.ContentLength=raw.Length;
        using(var output=request.GetRequestStream()) output.Write(raw,0,raw.Length);
        try {using(var res=(HttpWebResponse)request.GetResponse()) return (int)res.StatusCode;}
        catch(WebException e){
            if(e.Response==null) throw;
            using(var res=(HttpWebResponse)e.Response) return (int)res.StatusCode;
        }
    }

    private static void Bad(string method,string args)
    {
        try {ManualReader.Parameters(method,args);}
        catch(FormatException){return;}
        catch(InvalidOperationException){return;}
        throw new Exception("未拒绝无效查询 "+method);
    }
    [STAThread]
    public static int Main()
    {
        try { Run(); return 0; }
        catch(Exception e)
        {
            Console.Error.WriteLine("FAIL: "+e.GetType().Name+" "+e.Message);
            return 1;
        }
    }
    private static void Run()
    {
        Expect(ManualReader.Parameters("GetStatus","{}").Count==0,"状态");
        Expect(Convert.ToInt64(ManualReader.Parameters("GetLoadCase","{\"id\":0}")["id"])==0,"零号工况");
        Expect(ManualReader.Parameters("GetUnit","{\"pid\": 123, \"id\": 9}").Count==2,"目标进程");
        Bad("GetUnit","{}");Bad("GetNode","{\"id\":0}");Bad("GetUnit","{\"id\":1,\"id\":2}");
        Bad("GetNode","{\"id\":true}");Bad("GetStatus","{\"pid\":1.5}");Bad("GetUnit","{\"id\":1,\"command\":\"other\"}");
        Bad("SetUnit","{}");Bad("Calculate","{}");Bad("GetLoadCase","{\"id\":2147483648}");
        Expect(ViewerJson.Text("https://example.invalid/path")=="https://example.invalid/path","无凭证的 URL");
        Expect(ViewerJson.Text(@"D:\Users\EXAMPLE.NAME")=="[路径已隐藏]","主目录脱敏");
        Expect(!ViewerJson.Format(new {auth="old-test", personal=new { cookie="old-test" }}).Contains("old-test"),"凭据字段");
        Expect(!ViewerJson.Text("Authorization: Bearer fake-only").Contains("fake-only"),"消息中的凭据");
        var calls=new List<ApiCall>();
        using(var service = new ViewerService())
        {
            service.CallChanged+=c=>{lock(calls)calls.Add(c);};
            service.Start();
            Expect(service.IsListening,"请先关闭其他占用监听端口的查看器。");
            var uri=service.Address;
            var start=ViewerJson.Encode(new {id="sample42",phase="start",source="API",path="GetUnit",
                method="读取",purpose="查询杆件",model=@"D:\confidential\sample.dwg",
                request=new {id=42,meta=new {api_key="fake-value",authorization="hidden"},notes="风向、时间与 φ"}});
            Expect(Post(uri,start,false)==403,"缺少标记");
            Expect(Post(uri+"/other",start,true)==404,"路由");
            Expect(Post(uri,"{",true)==400,"错误 JSON");
            Expect(Post(uri,"{}",true)==400,"空事件");
            Expect(Post(uri,start,true)==200,"接收开始");
            var end=ViewerJson.Encode(new {id="sample42",phase="finish",status="成功",elapsedMs=23,
                response=new {ID=42,section=new {Name="测试截面"},cookie="private-test",v=new[]{1,2,3}}});
            Expect(Post(uri,end,true)==200,"接收结束");
            Expect(calls.Count==2 && calls[0].IsPending && calls[0].Id==calls[1].Id && calls[1].Time==calls[0].Time &&
                calls[1].ElapsedMilliseconds==23 && calls[1].Request==calls[0].Request && calls[1].Path=="GetUnit","事件配对");
            Expect(calls[1].Model=="sample.dwg" && !calls[1].Request.Contains("fake-value") &&
                !calls[1].Response.Contains("private-test") && calls[1].Response.Contains("测试截面"),"嵌套脱敏");
            Expect(Post(uri,ViewerJson.Encode(new {id="external-id",path="READ",status="警告",response=new {unavailable=1}}),true)==200,"警告");
            var invalid=service.SendManualAsync("Delete","{\"token\":\"manual-hidden\"}").GetAwaiter().GetResult();
            Expect(invalid.IsError && invalid.Source=="手写","手写操作白名单");
            var longText=new string('数',200000);
            Expect(Post(uri,ViewerJson.Encode(new {path="SCAN",response=new {detail=longText}}),true)==200,"大响应");
            Expect(calls.Last().Response.Contains(longText),"摘要不得破坏原文");
            var sample=ViewerJson.Format(new { id=2,section=new { Name="示例截面" } });
            Expect(LineNotes.Annotate(sample,"GetUnit").Contains("截面"),"正文中文注释");
            Expect(ReferenceWindow.Queries.Length==9,"手写请求选项");
            foreach (var query in ReferenceWindow.Queries) ManualReader.Parameters(query.Name,query.Example);
            var filename=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"synthetic-session.json");
            service.Export(filename,calls.Where(c=>!c.IsPending));
            string saved=File.ReadAllText(filename,Encoding.UTF8);
            Expect(!saved.Contains("external-id") && !saved.Contains("confidential") && !saved.Contains("fake-value") && !saved.Contains("private-test")
                && !saved.Contains("manual-hidden") && saved.Contains("测试截面") && saved.Contains(longText),"日志脱敏与全文导出");
            Expect(((object[])ViewerJson.Object(saved)["calls"]).Length==4,"JSON 日志回读");
        }
        using(var restart=new ViewerService())
        {
            restart.Start();
            Expect(restart.IsListening,"关闭后端口释放");
        }
        Console.WriteLine("PASS: 本机监听、事件关联、警告、只读校验、脱敏、长响应、导出及端口释放");
    }
}

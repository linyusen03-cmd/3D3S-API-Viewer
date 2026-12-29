using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed class ViewerService : IDisposable
{
    private const string Prefix="http://127.0.0.1:18766/";
    private readonly object sync=new object();
    private readonly Dictionary<string,ApiCall> pending=new Dictionary<string,ApiCall>();
    private readonly HttpListener server=new HttpListener { IgnoreWriteExceptions=true };
    private readonly SemaphoreSlim slots=new SemaphoreSlim(8);
    private static readonly Regex ValidId=new Regex(@"^[A-Za-z0-9_.:\-]{1,128}\z",RegexOptions.CultureInvariant);
    private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    private volatile bool closed;
    private int manual;
    private long pendingChars;
    private void Forget(string id)
    {
        ApiCall stored;
        if(!pending.TryGetValue(id,out stored)) return;
        pendingChars-=stored.Request.Length+stored.Response.Length;
        pending.Remove(id);
    }

    public event Action<ApiCall> CallChanged;
    public event Action<string> StateChanged;
    public string Address { get { return Prefix+"3d3s/events"; } }
    public bool IsListening { get { return !closed && server.IsListening; } }
    public bool HasManualQuery { get {return Thread.VolatileRead(ref manual)!=0;} }

    public void Start()
    {
        if (closed || server.IsListening) return;
        try
        {
            server.Prefixes.Add(Prefix);
            server.Start();
            State("正在监听");
            ThreadPool.QueueUserWorkItem(delegate { Accept(); });
        }
        catch(HttpListenerException ex)
        {
            State(ex.ErrorCode==183 || ex.ErrorCode==32 ? "监听失败，端口 18766 已占用" :
                  "监听失败，系统错误 " + ex.ErrorCode);
        }
        catch(Exception ex) { State("监听失败，" + ViewerJson.Label(ex.Message,80)); }
    }

    private void State(string s)
    {
        var fn=StateChanged;
        if (fn!=null && !closed) fn(s);
    }

    private void Notify(ApiCall call)
    {
        var fn=CallChanged;
        if (fn!=null && !closed) fn(call);
    }

    private void Accept()
    {
        while (!closed)
        {
            HttpListenerContext ctx;
            try {ctx=server.GetContext();}
            catch (HttpListenerException) {break;}
            catch (ObjectDisposedException) {break;}
            catch (InvalidOperationException) {break;}
            if(!slots.Wait(0)) {Reply(ctx,503,"busy");continue;}
            ThreadPool.QueueUserWorkItem(delegate(object obj)
            {
                try {Receive((HttpListenerContext)obj);}
                finally {slots.Release();}
            },ctx);
        }
        if(!closed) State("监听已停止");
    }

    private static void Reply(HttpListenerContext ctx,int code,string message)
    {
        try
        {
            var r=ctx.Response;
            r.StatusCode=code;
            r.ContentType="application/json; charset=utf-8";
            r.Headers["Cache-Control"]="no-store";
            r.Headers["X-Content-Type-Options"]="nosniff";
            byte[] body=Utf8.GetBytes(code==200 ? "{\"ok\":true}" : "{\"ok\":false,\"error\":\""+message+"\"}");
            r.ContentLength64=body.Length;
            r.OutputStream.Write(body,0,body.Length);
            r.Close();
        }
        catch(Exception) {try {ctx.Response.Abort();} catch {}}
    }

    private void Receive(HttpListenerContext ctx)
    {
        try
        {
            var req=ctx.Request;
            if (!IPAddress.IsLoopback(req.RemoteEndPoint.Address) || req.Headers["X-3D3S-Monitor"]!="1" ||
                req.Headers["Origin"]!=null || req.Headers["Sec-Fetch-Site"]!=null)
            {Reply(ctx,403,"local monitor header required");return;}
            if (req.RawUrl=="/3d3s/health" && req.HttpMethod=="GET")
            {Reply(ctx,200,"");return;}
            if (req.RawUrl!="/3d3s/events") {Reply(ctx,404,"event endpoint only");return;}
            if (req.HttpMethod!="POST") {Reply(ctx,405,"POST required");return;}
            if (!String.Equals((req.ContentType??"").Split(';')[0].Trim(),"application/json",StringComparison.OrdinalIgnoreCase))
            {Reply(ctx,415,"application/json required");return;}
            if (req.ContentLength64<1 || req.ContentLength64>ViewerJson.MaxBody)
            {Reply(ctx,413,"invalid event size");return;}
            var body=new byte[(int)req.ContentLength64];
            int n=0;
            while(n<body.Length)
            {
                int got=req.InputStream.Read(body,n,body.Length-n);
                if(got==0) throw new EndOfStreamException();
                n+=got;
            }
            AcceptEvent(ViewerJson.Object(Utf8.GetString(body)));
            Reply(ctx,200,"");
        }
        catch (Exception) {Reply(ctx,400,"invalid event");}
    }

    private static int Pid(Dictionary<string,object> evt,int fallback)
    {
        object raw;
        if (!evt.TryGetValue("pid",out raw) || raw==null) return fallback;
        int pid;
        return Int32.TryParse(raw.ToString(),out pid) && pid>0 ? pid : fallback;
    }

    private static string Field(Dictionary<string,object> evt,string key,string fallback,int size)
    {
        var v=ViewerJson.Label(ViewerJson.Str(evt,key),size);
        return String.IsNullOrEmpty(v)?fallback:v;
    }

    // 网络入口只接收事件，绝不按上报的方法执行任何操作。
    internal void AcceptEvent(Dictionary<string,object> evt)
    {
        string phase=ViewerJson.Str(evt,"phase","call");
        string id=ViewerJson.Str(evt,"id");
        if (phase=="call" && id=="") id=Guid.NewGuid().ToString("N");
        if(!ValidId.IsMatch(id) || (phase!="call" && phase!="start" && phase!="finish"))
            throw new FormatException("无效事件");
        string path=Field(evt,"path","",150);
        object obj;
        string request=evt.TryGetValue("request",out obj)?ViewerJson.Format(obj):null;
        string response=evt.TryGetValue("response",out obj)?ViewerJson.Format(obj):null;
        lock(sync)
        {
            ApiCall previous;
            pending.TryGetValue(id,out previous);
            var t=DateTime.Now;
            if (previous==null && path.Length==0) throw new FormatException("缺少接口名");
            string status=phase=="start" ? "执行中" : Field(evt,"status","成功",12);
            if(phase!="start" && !new[]{"成功","失败","警告"}.Contains(status))
                throw new FormatException("无效状态");
            object trunc;
            var responseFields=obj as Dictionary<string,object>;
            if(status=="成功" && responseFields!=null &&
               responseFields.TryGetValue("truncated",out trunc) && Object.Equals(trunc,true))
                status="警告";
            long ms;
            long? elapsed=null;
            if(phase!="start")
            {
                if(evt.TryGetValue("elapsedMs",out obj) && obj!=null &&
                   Int64.TryParse(obj.ToString(),out ms) && ms>=0) elapsed=ms;
                else if(previous!=null) elapsed=Math.Max(0L,(long)(t-previous.Time).TotalMilliseconds);
            }
            var call=new ApiCall {
                Id="event:"+id, Time=previous!=null?previous.Time:t,
                Method=Field(evt,"method",previous!=null?previous.Method:"调用",24),
                Source=Field(evt,"source",previous!=null?previous.Source:"接入",24),
                Path=path.Length>0?path:previous.Path,
                Purpose=Field(evt,"purpose",previous!=null?previous.Purpose:path,180),
                Model=Field(evt,"model",previous!=null?previous.Model:"",240),
                Pid=Pid(evt,previous!=null?previous.Pid:0),
                Status=status, ElapsedMilliseconds=elapsed,
                Request=request??(previous!=null?previous.Request:"{}"),
                Response=response??(phase=="start"?"":"null")
            };
            Forget(id);
            if(phase=="start")
            {
                pending[id]=call;
                pendingChars+=call.Request.Length+call.Response.Length;
                while (pending.Count>2000 || pendingChars>16L*1024*1024)
                    Forget(pending.OrderBy(k=>k.Value.Time).First().Key);
            }
            Notify(call);
        }
    }

    public Task<ApiCall> SendManualAsync(string method,string argumentsJson)
    {
        return Task.Run(delegate {
            var watch=Stopwatch.StartNew();
            string purpose=ManualReader.Purpose(method);
            var call=new ApiCall { Time=DateTime.Now, Id="manual:"+Guid.NewGuid().ToString("N"),
                Method="查询",Source="手写",Path=ViewerJson.Label(method,70),Purpose=purpose,
                Request="{}",Response="",Status="执行中",Model="" };
            bool occupied=false;
            try
            {
                if (closed) throw new InvalidOperationException("查看器已关闭。");
                Dictionary<string,object> args;
                try {args=ManualReader.Parameters(method,argumentsJson);}
                catch (FormatException)
                {
                    if (!String.IsNullOrWhiteSpace(argumentsJson) && argumentsJson.Length<=4096)
                    {
                        try {call.Request=ViewerJson.Format(ViewerJson.Object(argumentsJson));}
                        catch {call.Request=ViewerJson.Format(new {invalid="JSON 格式错误，未发送"});}
                    }
                    throw;
                }
                call.Pid=Pid(args,0);
                call.Request=ViewerJson.Format(args);
                if(Interlocked.CompareExchange(ref manual,1,0)!=0)
                    throw new InvalidOperationException("上一条只读查询尚未完成，请稍后再试。");
                occupied=true;
                Notify(new ApiCall { Id=call.Id,Time=call.Time,Method=call.Method,Source=call.Source,Path=call.Path,
                    Purpose=call.Purpose,Pid=call.Pid,Request=call.Request,Response="",Status="执行中",Model="" });
                var response=ManualReader.Send(method,args);
                call.Model=Field(response,"model","",240);
                call.Pid=Pid(response,call.Pid);
                object value;
                if(!response.TryGetValue("ok",out value) || !(value is bool) || !(bool)value)
                    throw new InvalidOperationException(ViewerJson.Str(response,"error","读取失败，未获得有效返回。"));
                if(!response.TryGetValue("data",out value)) throw new InvalidDataException("响应缺少数据。");
                call.Status="成功";
                call.Response=ViewerJson.Format(value);
            }
            catch(Exception e)
            {
                call.Status="失败";
                call.Response=ViewerJson.Format(new { error=ViewerJson.Label(e.GetBaseException().Message,600) });
            }
            finally
            {
                watch.Stop();
                if(occupied) Interlocked.Exchange(ref manual,0);
            }
            call.ElapsedMilliseconds=watch.ElapsedMilliseconds;
            Notify(call);
            return call;
        });
    }

    public void Export(string filePath,IEnumerable<ApiCall> calls)
    {
        ViewerJson.Export(filePath,calls);
    }

    public void Dispose()
    {
        if(closed) return;
        closed=true;
        try {server.Close();} catch(ObjectDisposedException){}
        lock(sync) {pending.Clear();pendingChars=0;}
    }
}

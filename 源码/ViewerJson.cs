using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// 所有可以展示、复制或导出的数据先经过同一套字段和路径处理。
internal static class ViewerJson
{
    internal const int MaxBody = 2097152;
    private const string Mask = "[已隐藏]";
    private static readonly Regex PrivateKey = new Regex(
        @"authorization|^auth$|^pass$|password|passwd|apikey|mapikey|accesskey|privatekey|secret|token|cookie|credential|sessionkey|connectionstring|(?:^pwd$)|(?:^key$)|密钥|口令|密码|令牌|凭据",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex EmbeddedKey = new Regex(
        @"(?i)([""']?(?:authorization|auth|(?:m?api|access|private)[_\- ]?key|password|passwd|pwd|(?:access[_\- ]?|refresh[_\- ]?)?token|secret|cookie|密钥|口令|密码|令牌)[""']?\s*[:=]\s*)(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\r\n,;}]*)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Bearer = new Regex(@"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9._~+/\-=]+");
    private static readonly Regex DiskPath = new Regex(
        @"(?:(?<![A-Za-z0-9])[A-Za-z]:[\\/]+|\\\\[^\\/\r\n]+[\\/]|/(?:home|Users|mnt|var|tmp)/)[^""'<>\r\n|?*]*",
        RegexOptions.Compiled);
    private static readonly Regex UrlSecret = new Regex(@"(?i)(\b(?:https?|amqps?)://)[^/\s""'@]+@", RegexOptions.Compiled);

    private static JavaScriptSerializer Codec()
    {
        return new JavaScriptSerializer { MaxJsonLength = 12 * MaxBody, RecursionLimit = 56 };
    }

    internal static Dictionary<string,object> Object(string text)
    {
        var d = Codec().DeserializeObject(text) as Dictionary<string,object>;
        if (d == null) throw new FormatException("需要 JSON 对象。");
        return d;
    }

    internal static string Encode(object value) { return Codec().Serialize(value); }

    internal static string Str(Dictionary<string,object> obj, string key, string fallback = "")
    {
        object v;
        return obj.TryGetValue(key, out v) && v is string ? (string)v : fallback;
    }

    internal static string Text(string text)
    {
        if (String.IsNullOrEmpty(text)) return "";
        string safe = text.Replace("\0","").Replace("\u202E","");
        safe = UrlSecret.Replace(safe, "$1" + Mask + "@");
        safe = EmbeddedKey.Replace(safe, "$1" + Mask);
        safe = Bearer.Replace(safe, "$1 " + Mask);
        return DiskPath.Replace(safe, match =>
        {
            string path = match.Value;
            if (Regex.IsMatch(path, @"(?i)^(?:[A-Z]:[\\/]+Users|/Users|/home)[\\/]+[^\\/]+$"))
                return "[路径已隐藏]";
            int slash = Math.Max(path.LastIndexOf('/'),path.LastIndexOf('\\'));
            string name = path.Substring(slash+1);
            // 无扩展名的目录和用户主目录也不直接显示。
            return name.LastIndexOf('.') > 0 && name.Length <= 220 ? name : "[路径已隐藏]";
        });
    }

    internal static string Label(string value, int limit)
    {
        string s = Text(value).Replace('\n',' ').Replace('\r',' ').Replace('\t',' ').Trim();
        return s.Length <= limit ? s : s.Substring(0,limit) + "…";
    }

    private static object Clean(object value, int depth)
    {
        if (depth>44) return "[层级过深]";
        if (value == null) return null;
        var text = value as string;
        if (text != null) return Text(text);
        var d = value as IDictionary;
        if (d != null)
        {
            var safe = new Dictionary<string,object>();
            foreach (DictionaryEntry item in d)
            {
                string key = Convert.ToString(item.Key, CultureInfo.InvariantCulture);
                string k = key.Replace("-","").Replace("_","").Replace(" ","");
                safe[Text(key)] = PrivateKey.IsMatch(k) ? Mask : Clean(item.Value,depth+1);
            }
            return safe;
        }
        var list = value as IEnumerable;
        if (list != null)
        {
            var safe = new List<object>();
            foreach (object item in list) safe.Add(Clean(item,depth+1));
            return safe;
        }
        if (!value.GetType().IsValueType) return Clean(Codec().DeserializeObject(Encode(value)),depth+1);
        return value;
    }

    internal static string Format(object obj)
    {
        string json = Encode(Clean(obj,0));
        if (json.Length>650000) return json;
        return Indent(json);
    }

    internal static string Indent(string json)
    {
        var text=new StringBuilder(json.Length+40);
        bool quoted=false, escaped=false;
        int depth=0;
        for (int i=0;i<json.Length;i++)
        {
            char c=json[i];
            if (quoted)
            {
                text.Append(c);
                if (escaped) escaped=false;
                else if (c=='\\') escaped=true;
                else if (c=='"') quoted=false;
                continue;
            }
            if (c=='"') {quoted=true; text.Append(c);}
            else if (c=='{' || c=='[')
            {
                text.Append(c);
                if (i+1<json.Length && json[i+1]==(c=='{'?'}':']')) {text.Append(json[++i]);continue;}
                text.AppendLine().Append(' ',2 * ++depth);
            }
            else if (c=='}' || c==']') text.AppendLine().Append(' ',2 * --depth).Append(c);
            else if (c==',') text.Append(',').AppendLine().Append(' ',depth * 2);
            else if (c==':') text.Append(": ");
            else text.Append(c);
            if (text.Length>2*MaxBody) return json;
        }
        return text.ToString();
    }

    private static object Body(string text)
    {
        if (String.IsNullOrWhiteSpace(text)) return null;
        try { return Clean(Codec().DeserializeObject(text),0); }
        catch { return Text(text); }
    }

    internal static void Export(string path, IEnumerable<ApiCall> calls)
    {
        using(var output = new StreamWriter(path,false,new UTF8Encoding(false)))
        {
            output.WriteLine("{\"version\":1,\"exportedAt\":"+Encode(DateTime.Now.ToString("o"))+",\"calls\":[");
            int sequence=0;
            foreach (ApiCall c in calls)
            {
                if (sequence!=0) output.WriteLine(",");
                output.Write(Encode(new {
                    id=++sequence, time=c.Time.ToString("o"), source=c.Source, method=c.Method, path=c.Path,
                    purpose=c.Purpose, status=c.Status, elapsedMs=c.ElapsedMilliseconds, model=c.Model, pid=c.Pid,
                    request=Body(c.Request), response=Body(c.Response)
                }));
            }
            output.WriteLine("]}");
        }
    }
}

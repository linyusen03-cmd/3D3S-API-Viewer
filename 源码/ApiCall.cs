using System;
using System.Drawing;
using System.Windows.Forms;
// 兼容 .NET Framework 4.8 / csc.exe (C# 5)，统一使用全局命名空间。
internal sealed class ApiCall {
    public string Id;
    public DateTime Time;
    public string Source;          // COM / API / .NET / 报告 / 手写
    public string Method;          // 读取 / 修改 / 计算 / 验算 / 保存 / 连接 / 解析 / 查询
    public string Path;            // 接口名如 GetUnit 或 Model.Calculate
    public string Purpose;
    public string Status;          // 执行中 / 成功 / 失败 / 警告
    public long? ElapsedMilliseconds;
    public string Request;         // JSON 已格式化与脱敏
    public string Response;        // JSON 已格式化与脱敏
    public string Model;           // 文件名
    public int Pid;
    public bool IsError {get{return Status=="失败";}}
    public bool IsPending {get{return Status=="执行中";}}
}

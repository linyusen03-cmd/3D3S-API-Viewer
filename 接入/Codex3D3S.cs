using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using Autodesk.AutoCAD.Runtime;
using App = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(Codex3D3S.Entry))]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Codex3D3S {
    // 按需调用本机 3D3S 2024.3 的公开命令入口。不修改菜单、配置或数据库。
    public sealed class Entry {
        const string Root = @"C:\Tonglei Civil\3D3S Design 2024\ACAD18_X64";
        [CommandMethod("CX3DSAPI24", CommandFlags.Modal | CommandFlags.NoHistory)]
        public static void Connect() {
            var doc=App.DocumentManager.MdiActiveDocument;
            if (doc==null) return;
            try {
                bool platform=false;
                foreach (ProcessModule m in Process.GetCurrentProcess().Modules) {
                    if (String.Equals(m.FileName, Path.Combine(Root,"tjBaseFun.arx"),StringComparison.OrdinalIgnoreCase)) {
                        platform=true;
                        break;
                    }
                }
                if (!platform) throw new InvalidOperationException("3D3S 2024.3 for AutoCAD 2018 is not ready.");
                // 只接受固定的本机原厂组件。使用其公开的 C# 命令，等外部客户端发出 Finish。
                string path=Path.Combine(Root,"tj3d3sApiFor3d3s.dll");
                var library=Assembly.LoadFrom(path);
                if (!String.Equals(library.Location,path,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Inconsistent 3D3S API assembly path.");
                var api=library.GetType("TJ3d3sCommandTemplate.TJ3d3sCommand",true);
                if ((string)api.GetMethod("getCommandName1").Invoke(null,null)!="tj3d3sApi")
                    throw new InvalidOperationException("Unsupported 3D3S command.");
                api.GetMethod("execute1", BindingFlags.Public|BindingFlags.Static).Invoke(null,null);
            } catch(System.Exception err) {
                doc.Editor.WriteMessage("\nCX3DSAPI24: "+err.GetBaseException().Message+"\n");
            }
        }
    }
}

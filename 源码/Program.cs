using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Reflection;
[assembly: AssemblyTitle("3D3S API 请求查看器")]
[assembly: AssemblyProduct("3D3S API 请求查看器")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

internal static class Program
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main()
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool created;
        using(var instance=new Mutex(true,@"Local\3D3S.ApiViewer.Console.v1",out created))
        {
            if(!created)
            {
                MessageBox.Show("查看器已经启动，请返回已打开的窗口。","3D3S API 请求查看器", MessageBoxButtons.OK,MessageBoxIcon.Information);
                return;
            }
            try
            {
                using (var window = new MonitorWindow())
                using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath))
                {
                    if (icon != null) window.Icon = icon;
                    Application.Run(window);
                }
            }
            finally {instance.ReleaseMutex();}
        }
    }
}

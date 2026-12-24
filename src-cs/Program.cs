using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.Core;
using dekisugiwin.UI;

namespace dekisugiwin
{
    internal static class Program
    {
        private static Mutex _appMutex = null;

        [STAThread]
        private static void Main(string[] args)
        {
            // 1. 网络安全协议与连接池兼容 (启用 TLS 1.2 / 1.3 并维持默认严格证书校验)
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }
                ServicePointManager.DefaultConnectionLimit = 64;
                ServicePointManager.Expect100Continue = false;
            }
            catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 2. 自更新重启等待与 CLI 子命令优先处理（先于单实例互斥检查，防止与主进程死锁）
            if (args != null && args.Length > 0)
            {
                CoreLifecycleEngine.HandleRestartWaitArg(args);
                if (CoreLifecycleEngine.ProcessCommandLineArgs(args))
                {
                    return;
                }
            }

            bool isNewInstance = false;
            try
            {
                _appMutex = new Mutex(true, @"Global\dekisugiwinSingleInstanceMutex", out isNewInstance);
            }
            catch
            {
                try { _appMutex = new Mutex(true, "dekisugiwinSingleInstanceMutex", out isNewInstance); } catch { isNewInstance = true; }
            }

            if (!isNewInstance)
            {
                bool signaled = false;
                try
                {
                    using (EventWaitHandle showEvt = EventWaitHandle.OpenExisting(@"Global\dekisugiwinShowEvent"))
                    {
                        signaled = showEvt.Set();
                    }
                }
                catch { }

                if (!signaled)
                {
                    try
                    {
                        using (EventWaitHandle showEvt = EventWaitHandle.OpenExisting("dekisugiwinShowEvent"))
                        {
                            showEvt.Set();
                        }
                    }
                    catch { }
                }

                if (_appMutex != null)
                {
                    try { _appMutex.Close(); } catch { }
                    _appMutex = null;
                }
                return;
            }

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => LogCrash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => LogCrash(e.ExceptionObject as Exception);
            Application.AddMessageFilter(BlockFilter.Instance);

            bool startMinimized = CoreLifecycleEngine.StartMinimizedFlag;
            if (!startMinimized && args != null)
            {
                foreach (string arg in args)
                {
                    if (string.Equals(arg, "-minimized", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(arg, "-startup", StringComparison.OrdinalIgnoreCase))
                    {
                        startMinimized = true;
                        break;
                    }
                }
            }

            try
            {
                ApplicationContext appContext = new ApplicationContext();
                using (FormMain mainForm = new FormMain(appContext, startMinimized))
                {
                    if (!startMinimized)
                    {
                        mainForm.ShowForegroundForm(true);
                    }
                    Application.Run(appContext);
                }
            }
            finally
            {
                if (_appMutex != null)
                {
                    try { _appMutex.ReleaseMutex(); } catch { }
                    try { _appMutex.Close(); } catch { }
                    _appMutex = null;
                }
            }
        }

        private static void LogCrash(Exception ex)
        {
            if (ex == null) return;
            try
            {
                string logDir = CoreLifecycleEngine.LogDir;
                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
                string crashFile = Path.Combine(logDir, "crash.log");
                File.AppendAllText(crashFile, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + ex.ToString() + "\r\n\r\n");
            }
            catch { }
        }
    }
}

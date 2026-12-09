using System;
using System.IO;
using System.Reflection;
using System.Windows;
using UserDM.Wpf.Models;
using UserDM.Wpf.Services;

[assembly: AssemblyTitle("用户资料转移工具")]
[assembly: AssemblyDescription("用户资料转移工具")]
[assembly: AssemblyProduct("用户资料转移工具")]
[assembly: AssemblyVersion("4.0.0.0")]
[assembly: AssemblyFileVersion("4.0.0.0")]

namespace UserDM.Wpf
{
    /// <summary>
    /// 应用程序入口：完成启动前的环境检查与初始化。
    /// </summary>
    public partial class App : Application
    {
        private static System.Threading.Mutex _singleInstanceMutex;

        /// <summary>
        /// 启动前完成：标题读取、单实例检查、PE 环境检查、系统版本检查。
        /// </summary>
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // manifest 已声明 longPathAware，但 .NET Framework 4.8 的 System.IO 默认仍走旧路径处理，
            // 必须在首次 Path/File 操作前关掉旧处理与长路径拦截，两者缺一不可。
            try
            {
                AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
                AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            }
            catch (Exception)
            {
                // 运行时不支持时沿用短路径行为，不影响启动。
            }

            try
            {
                if (!PreflightChecks(ReadConfiguredTitle()))
                {
                    Shutdown();
                    return;
                }

                AppSettings settings = ConfigService.Load();
                MainWindow window = new MainWindow(settings);
                MainWindow = window;
                window.Show();
            }
            catch (Exception ex)
            {
                ShowStartupPrompt("程序初始化失败：" + ex.Message, ReadConfiguredTitle(), Controls.DialogIcon.Error);
                Shutdown();
            }
        }

        /// <summary>读取 INI 里的标题；读不到或内容异常时回落默认标题，保证提示框一定能显示。</summary>
        private static string ReadConfiguredTitle()
        {
            try
            {
                return ConfigService.SanitizeSingleLine(
                    ConfigService.ReadIni(ConfigService.GetIniPath(), "config", "Title", Strings.AppTitleDefault),
                    80, Strings.AppTitleDefault);
            }
            catch (Exception)
            {
                return Strings.AppTitleDefault;
            }
        }

        /// <summary>
        /// 启动期提示框：主窗口尚未创建，弹窗本身失败时不能把启动流程一起打断，
        /// 否则用户既看不到原因也看不到界面。
        /// </summary>
        private static void ShowStartupPrompt(string message, string title, Controls.DialogIcon icon)
        {
            try
            {
                Controls.DialogWindow.ShowInfo(message, title, icon);
            }
            catch (Exception)
            {
                // 提示框显示失败只能放弃提示，程序仍按原流程退出。
            }
        }

        /// <summary>
        /// 执行全部前置检查，返回 false 表示应当退出程序。
        /// </summary>
        private bool PreflightChecks(string title)
        {
            // 上次操作被强杀/崩溃时 pending 标记会残留：注册表与目录可能停在中间态，必须让用户知道。
            try
            {
                string pending = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UserDM.pending.log");
                if (File.Exists(pending))
                {
                    ShowStartupPrompt(
                        "检测到上次操作未正常结束，注册表与目录可能处于中间状态。\r\n"
                        + "请核对程序目录下的 UserDM.failure.log 与各目录位置后再继续操作。",
                        title, Controls.DialogIcon.Warning);
                    File.Delete(pending);
                }
            }
            catch (Exception)
            {
                // 提示/删除失败不阻断启动。
            }

            // 按用户隔离的单实例：同一用户的多个会话互斥，不同用户互不干扰。
            try
            {
                bool createdNew;
                _singleInstanceMutex = new System.Threading.Mutex(
                    true, @"Global\UserDM.Wpf." + GetCurrentUserSid(), out createdNew);
                if (!createdNew)
                {
                    ShowStartupPrompt(Strings.AlreadyRunning, title, Controls.DialogIcon.Warning);
                    return false;
                }
            }
            catch (Exception)
            {
                // Global\ 需要 SeCreateGlobalPrivilege，受限会话可能创建失败。
                // 退回会话级互斥量仍能阻止同一用户在同一会话内重复启动。
                try
                {
                    bool createdNew;
                    _singleInstanceMutex = new System.Threading.Mutex(
                        true, @"Local\UserDM.Wpf." + GetCurrentUserSid(), out createdNew);
                    if (!createdNew)
                    {
                        ShowStartupPrompt(Strings.AlreadyRunning, title, Controls.DialogIcon.Warning);
                        return false;
                    }
                }
                catch (Exception)
                {
                    // 两种都失败时放行，避免判重机制本身导致无法启动。
                }
            }

            if (SystemService.IsPeEnvironment())
            {
                ShowStartupPrompt(Strings.PeNotSupported, title, Controls.DialogIcon.Warning);
                return false;
            }

            if (SystemService.GetOsVersion() < 6.1)
            {
                ShowStartupPrompt(Strings.OldOsNotSupported, title, Controls.DialogIcon.Warning);
                return false;
            }

            return true;
        }

        /// <summary>当前用户 SID，用于把单实例互斥量限定在本用户范围。</summary>
        private static string GetCurrentUserSid()
        {
            try
            {
                System.Security.Principal.WindowsIdentity identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                if (identity != null && identity.User != null)
                {
                    return identity.User.Value;
                }
            }
            catch (Exception)
            {
                // 取不到 SID 时退化为用户名。
            }
            return Environment.UserName;
        }
    }
}

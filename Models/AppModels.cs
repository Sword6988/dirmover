using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace UserDM.Wpf.Models
{
    /// <summary>
    /// 列表中的一条目录项：名称、注册表值名、默认路径、GUID 以及当前/目标路径。
    /// </summary>
    public class DirectoryItem : INotifyPropertyChanged
    {
        private bool _isChecked;
        private string _currentPath = string.Empty;
        private string _targetPath = string.Empty;

        /// <summary>中文显示名称。</summary>
        public string Name { get; set; }

        /// <summary>注册表值名（TEMP 项为 Environment 下的 TEMP）。</summary>
        public string ValueName { get; set; }

        /// <summary>HKCU 下的子键：User Shell Folders 或 Environment。</summary>
        public string RegistryKey { get; set; }

        /// <summary>未展开的默认路径（含 %USERPROFILE%）。</summary>
        public string DefaultPathRaw { get; set; }

        /// <summary>展开环境变量后的默认路径。</summary>
        public string DefaultPathExpanded { get; set; }

        /// <summary>Win10+ 下 User Shell Folders 的 GUID 值名，可能为空。</summary>
        public string GuidName { get; set; }

        /// <summary>目录末级文件夹名。</summary>
        public string LeafName { get; set; }

        /// <summary>是否勾选。</summary>
        public bool IsChecked
        {
            get { return _isChecked; }
            set
            {
                if (_isChecked != value)
                {
                    _isChecked = value;
                    OnPropertyChanged("IsChecked");
                }
            }
        }

        /// <summary>当前路径。</summary>
        public string CurrentPath
        {
            get { return _currentPath; }
            set
            {
                if (_currentPath != value)
                {
                    _currentPath = value;
                    OnPropertyChanged("CurrentPath");
                }
            }
        }

        /// <summary>转移目标路径。</summary>
        public string TargetPath
        {
            get { return _targetPath; }
            set
            {
                if (_targetPath != value)
                {
                    _targetPath = value;
                    OnPropertyChanged("TargetPath");
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>
        /// 由工作线程写入当前路径：只改值、不发通知。
        /// 在非 UI 线程发 PropertyChanged 会让 WPF 绑定在更新目标时跨线程访问控件，
        /// 绑定随即失效且不再恢复，故改完需在 UI 线程调用 <see cref="NotifyPathChanged"/>。
        /// </summary>
        public void SetCurrentPathQuiet(string path)
        {
            _currentPath = path;
        }

        /// <summary>路径被工作线程改写后，在 UI 线程重新触发一次通知，刷新列表显示。</summary>
        public void NotifyPathChanged()
        {
            OnPropertyChanged("CurrentPath");
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }
    }

    /// <summary>
    /// 启动时解析出的配置参数（来自 INI）。
    /// </summary>
    public class AppSettings
    {
        public string IniPath { get; set; }
        public string Title { get; set; }
        public string CnDiy { get; set; }
        public string Option { get; set; }
        public string Destination { get; set; }
        public bool UserDir { get; set; }
        public bool NoDriveKeep { get; set; }

        public AppSettings()
        {
            IniPath = string.Empty;
            Title = Strings.AppTitleDefault;
            CnDiy = "用户目录";
            Option = "0";
            Destination = "?";
            UserDir = true;
            NoDriveKeep = false;
        }
    }

    /// <summary>
    /// 界面中文文案常量。
    /// </summary>
    public static class Strings
    {
        public const string UserShellFoldersSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
        public const string EnvironmentSubKey = @"Environment";
        public const string AppTitleDefault = "用户资料转移工具";
        public const string AlreadyRunning = "貌似程序已经运行，请勿重复打开！";
        public const string PeNotSupported = "本工具不支持在PE环境下操作，点击确定退出！";
        public const string OldOsNotSupported = "没有XP系统测试，故不做支持，只支持Win7及以上系统，点击确定退出！";




        public const string BusyPreparing = "正在准备，请稍候……";

        public const string StatusIniReady = "〔{0}〕当前读取配置文件中的设置，点击开始转移执行操作！";
        public const string StatusDefaultReady = "默认使用推荐的设置和转移路径，点击开始转移执行操作！";
        public const string StatusIniPathInvalidKeep = "配置文件中的路径 [{0}] 无效，当前设置保持系统默认不变";
        public const string StatusIniPathInvalidOther = "配置文件中路径 [{0}] 无效，当前设置使用推荐转移路径";
        public const string StatusNoUsablePartition = "排除移动设备，本地磁盘没有找到可使用的目标分区，不能进行转移操作！";
        public const string StatusOnePartition = "本地磁盘只有一个分区，没有可使用的目标分区，不能进行转移操作！";
        public const string StatusNoDrive = "没有找到可使用的本地磁盘驱动器，不能进行转移操作！";

        public const string StatusTransferring = "正在转移【{0}】，请稍候……";
        public const string StatusTransferDone = "操作全部完成";
        public const string StatusNothingToDo = "未勾选或路径相同";
        public const string StatusRestoring = "正在执行【恢复到系统默认值】，请稍候……";
        public const string StatusRestoreDone = "操作成功，勾选的项目已全部恢复到系统默认值了";
        public const string StatusRestoreNothing = "勾选的项目已经是系统默认值了，无需操作！";

        public const string DesktopWarning = "检测到当前程序放在桌面并勾选了转移桌面，可能导致部分文件转移不完整！\r\n建议将本程序放在其它路径下运行！比如：D盘根目录\r\n\r\n点【是】继续运行\r\n点【否】取消本次操作";
        public const string TransferConfirm = "即将把勾选的目录转移到目标位置，并修改注册表、删除源目录。\r\n此操作影响范围较大，请确认已保存并关闭相关窗口。\r\n\r\n点【是】立即转移\r\n点【否】取消操作";
        public const string RestoreConfirm = "是否将勾选项目恢复到系统默认值，进行操作前请保存并关闭已打开的窗口！\r\n\r\n点【是】立即恢复\r\n点【否】取消操作";

        /// <summary>目录项按界面展示顺序排列。</summary>
        public static List<DirectoryItem> CreateDefinitions()
        {
            string usf = UserShellFoldersSubKey;
            List<DirectoryItem> list = new List<DirectoryItem>();
            list.Add(NewItem("我的文档", "Personal", "%USERPROFILE%\\Documents", "{F42EE2D3-909F-4907-8871-4C22FC0BF756}", usf));
            list.Add(NewItem("收藏夹", "Favorites", "%USERPROFILE%\\Favorites", string.Empty, usf));
            list.Add(NewItem("我的图片", "My Pictures", "%USERPROFILE%\\Pictures", "{0DDD015D-B06C-45D5-8C4C-F59713854639}", usf));
            list.Add(NewItem("我的音乐", "My Music", "%USERPROFILE%\\Music", "{A0C69A99-21C8-4671-8703-7934162FCF1D}", usf));
            list.Add(NewItem("我的视频", "My Video", "%USERPROFILE%\\Videos", "{35286A68-3C57-41A1-BBB1-0EAE73D76C95}", usf));
            list.Add(NewItem("下载目录", "{374DE290-123F-4565-9164-39C4925E467B}", "%USERPROFILE%\\Downloads", "{7D83EE9B-2244-4E70-B1F5-5393042AF1E4}", usf));
            list.Add(NewItem("桌面", "Desktop", "%USERPROFILE%\\Desktop", string.Empty, usf));
            return list;
        }

        private static DirectoryItem NewItem(string name, string valueName, string defaultPath, string guid, string registryKey)
        {
            DirectoryItem item = new DirectoryItem();
            item.Name = name;
            item.ValueName = valueName;
            item.RegistryKey = registryKey;
            item.DefaultPathRaw = defaultPath;
            item.DefaultPathExpanded = Environment.ExpandEnvironmentVariables(defaultPath);
            item.GuidName = guid;
            item.LeafName = GetLeafName(item.DefaultPathExpanded);
            return item;
        }

        /// <summary>等价于 shlwapi!PathFindFileNameW。</summary>
        public static string GetLeafName(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }
            string trimmed = path.TrimEnd('\\', '/');
            int index = trimmed.LastIndexOf('\\');
            if (index < 0)
            {
                index = trimmed.LastIndexOf('/');
            }
            return index >= 0 ? trimmed.Substring(index + 1) : trimmed;
        }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using UserDM.Wpf.Models;

namespace UserDM.Wpf.Services
{
    /// <summary>
    /// 目录转移 / 恢复与注册表 Shell Folders 写入。所有文件与注册表操作均捕获异常：
    /// 项目级错误写入 LastError 供调用方以红色文案呈现，不让程序崩溃。
    /// </summary>
    public class TransferService
    {
        private const string ShellFoldersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders";
        private const string UserShellFoldersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
        private const string EnvironmentKey = @"Environment";

        private readonly Action<string> _statusCallback;

        /// <summary>最近一次操作的项目级错误；为 null 表示没有出错。调用方据此区分"没事可做"与"出错了"。</summary>
        public string LastError { get; private set; }

        /// <summary>非致命的收尾警告（清理/KillExplorer/Desktop.ini）；不影响操作结果判定。</summary>
        public string Warning { get; private set; }

        public TransferService(Action<string> statusCallback)
        {
            _statusCallback = statusCallback;
        }

        /// <summary>累加非致命警告，保证多条警告都能在完成弹窗里看到。</summary>
        private void AppendWarning(string text)
        {
            Warning = Warning == null ? text : Warning + "；" + text;
            // 回调为空时只记录文本，避免提示本身把异常抛给调用方。
            if (_statusCallback != null)
            {
                _statusCallback(text);
            }
        }

        /// <summary>执行转移；返回是否有任何项目实际发生变化。</summary>
        public bool Transfer(IList<DirectoryItem> items, string destination, string cnDiy)
        {
            LastError = null;
            Warning = null;
            bool changed = false;
            // 本次操作中被跳过的重解析点（junction / 符号链接）按"源目录名\相对路径"收集，
            // 结束后聚合成一条告警：一个用户目录里可能有 3~7 个链接，逐个刷状态会淹没真正重要的提示。
            List<string> skippedReparseDirectories = new List<string>();
            List<string> skippedReparseFiles = new List<string>();

            foreach (DirectoryItem item in items)
            {
                if (!item.IsChecked)
                {
                    continue;
                }

                string current = (item.CurrentPath ?? string.Empty).TrimEnd('\\');
                string target = (item.TargetPath ?? string.Empty).TrimEnd('\\');
                if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // 源路径是盘符根或共享根时不能转移：IsSameOrUnder 只在目标同盘时生效，
                // 目标在另一盘时会直接放行，等于把整盘复制进目标（删除那步虽被 IsSafeDeleteTarget 拦住，副本已落盘）。
                // 只跳过该项，不影响其它项目。
                if (IsVolumeOrShareRoot(current))
                {
                    AppendWarning("已跳过路径异常的源目录：" + current);
                    continue;
                }

                // 源目录本身就是重解析点（注册表被外部工具指向了 junction / 符号链接）时同样跳过：
                // 继续执行等于"要转移的其实是链接背后的另一个目录"——复制会跟进去，
                // 删除会删掉链接指向的真实数据，两头都不可控。只跳过该项，不影响其它项目。
                if (IsReparsePoint(current))
                {
                    AppendWarning("已跳过重解析点源目录（junction/符号链接）：" + current);
                    continue;
                }

                // 目标落在源目录内部时会自我无限复制，直接中止整个操作。
                if (IsSameOrUnder(target, current))
                {
                    LastError = "目标路径位于源目录之内，已中止：" + current;
                    _statusCallback(LastError);
                    return false;
                }

                _statusCallback(string.Format(Strings.StatusTransferring, item.Name));

                try
                {
                    // 源目录已被删除（或所在盘符不可用）时不能继续：只写注册表会把路径指向
                    // 一个空目标，却报告"全部完成"。直接跳过，注册表与目标都保持原状。
                    if (!Directory.Exists(current))
                    {
                        AppendWarning("源目录不存在，已跳过：" + current);
                        continue;
                    }

                    // 1) 先复制。复制失败时源目录与注册表都保持原状，可直接重试。
                    CopyDirectoryRecursive(current, target, current, skippedReparseDirectories, skippedReparseFiles);

                    // 2) 再写注册表与目录属性。
                    // 当前目录列表不含 Environment 项，以下分支为兼容该注册表写法保留，正常流程不会进入。
                    bool isEnvironment = string.Equals(item.RegistryKey, Strings.EnvironmentSubKey, StringComparison.OrdinalIgnoreCase);
                    string registryKey = isEnvironment ? EnvironmentKey : UserShellFoldersKey;
                    if (!isEnvironment && !string.Equals(item.ValueName, "TEMP", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteRegistryValue(ShellFoldersKey, item.ValueName, target, RegistryValueKind.String);
                    }
                    WriteRegistryValue(registryKey, item.ValueName, target, RegistryValueKind.String);

                    if (SystemService.IsAboveWin61() && !string.IsNullOrEmpty(item.GuidName))
                    {
                        // TEMP 项的 GUID 名为 TMP，实际写入 HKCU\Environment\TMP。
                        WriteRegistryValue(registryKey, item.GuidName, target, RegistryValueKind.String);
                    }

                    SetSystemAttribute(target);

                    // 目标目录已不再是 Windows 的"已知文件夹"（那些目录在标准位置时名字由系统内部名称表给出，
                    // 与 desktop.ini 无关——实测 C:\Users\Default\Favorites 只有 ReadOnly 属性且根本没有 desktop.ini，
                    // 却照样显示"收藏夹"）。搬到新位置后名字改由目录里的 desktop.ini 决定，而系统给的那份用的是
                    // shell32 资源 ID，在新版 Windows 上可能不再返回中文：实测 Windows 11 build 26300 上
                    // Favorites 的 -21796 已经退化成英文 "Favorites"，同目录其它项（-21770 等）仍是中文。
                    // 因此这里统一写一份直接中文名，不再依赖系统资源 ID。
                    WriteFolderDisplayName(target, GetStandardFolderName(item.ValueName));

                    // 3) 最后删除源目录。任何一步失败都只留下"源完好 + 目标已有副本"的可重试状态。
                    if (IsSafeDeleteTarget(current))
                    {
                        ClearReadOnlyRecursive(current);
                        // 不能直接 Directory.Delete(current, true)：树内的 junction 会让它抛 IOException
                        // 并留下半删的源树（实测见 DeleteTreeSafely 注释），转移会误报"操作失败"。
                        DeleteTreeSafely(current);
                    }
                    else
                    {
                        AppendWarning("已跳过删除不安全的源目录：" + current);
                    }

                    item.SetCurrentPathQuiet(target);
                    changed = true;
                }
                catch (Exception ex)
                {
                    LastError = "操作失败：" + ex.Message;
                    _statusCallback(LastError);
                    return false;
                }
            }

            // 被跳过的链接在全部项目处理完后合并成一条告警（顺序在其它警告之后，便于用户按"提示"逐条读）。
            AppendReparseSkipWarning(skippedReparseDirectories, skippedReparseFiles);

            if (changed)
            {
                // 目标根目录必须带系统属性，Desktop.ini 里的别名才会被 Explorer 采纳。
                // 单独设置、单独失败：设置失败时不打断收尾清理，具体提示由 WriteDesktopIni 的复核统一给出。
                try
                {
                    SetSystemAttribute(destination);
                }
                catch (Exception)
                {
                    // 忽略：属性是否到位由 WriteDesktopIni 写完后复核并告警。
                }

                try
                {
                    CleanupUserFolder(destination, Environment.UserName);
                    SystemService.KillExplorer();
                }
                catch (Exception ex)
                {
                    AppendWarning("收尾清理未完成：" + ex.Message);
                }

                // 没有任何项目变化时不创建目标目录、不写 Desktop.ini。
                WriteDesktopIni(destination, cnDiy);
            }

            return changed;
        }

        /// <summary>恢复到系统默认路径；返回是否有任何项目实际发生变化。</summary>
        public bool Restore(IList<DirectoryItem> items)
        {
            LastError = null;
            Warning = null;
            bool changed = false;
            // 与 Transfer 一致：跳过的重解析点在全部项目处理完后聚合成一条告警。
            List<string> skippedReparseDirectories = new List<string>();
            List<string> skippedReparseFiles = new List<string>();
            // 不同项目可能位于不同目标根（D:\UserData、E:\UserData…），每个根都要清理。
            HashSet<string> movedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (DirectoryItem item in items)
            {
                if (!item.IsChecked)
                {
                    continue;
                }

                try
                {
                    bool isEnvironment = string.Equals(item.RegistryKey, Strings.EnvironmentSubKey, StringComparison.OrdinalIgnoreCase);
                    string registryKey = isEnvironment ? EnvironmentKey : UserShellFoldersKey;
                    string registered = ReadRegistryValue(registryKey, item.ValueName);
                    string current = (string.IsNullOrEmpty(registered)
                        ? item.CurrentPath
                        : Environment.ExpandEnvironmentVariables(registered)) ?? string.Empty;
                    // 保留去掉尾分隔符之前的原文：告警里显示 "D:\" 比 "D:" 更容易让用户看懂。
                    string currentDisplay = current;
                    current = current.TrimEnd('\\');
                    string defaultValue = (item.DefaultPathExpanded ?? string.Empty).TrimEnd('\\');

                    // 源路径是盘符根或共享根时必须跳过：注册表被外部工具改写成 D:\ 或 \\server\share 时，
                    // 继续执行等于把整盘/整共享复制进默认目录（删除那一步虽被 IsSafeDeleteTarget 拦下，
                    // 但几 GB 的副本已经落地）。只跳过这一项并告警，不影响其它项目恢复。
                    // 必须放在 IsSameOrUnder 之前：卷根会让该检查的语义退化（"D:" 是盘符相对路径，
                    // GetFullPath 解析结果取决于该盘的当前目录，无法可靠判断包含关系）。
                    if (IsVolumeOrShareRoot(current))
                    {
                        // 路径为空时也走这里，文案要能让用户看出"读到的是空值"。
                        AppendWarning("已跳过路径异常的源目录：" + (currentDisplay.Length == 0 ? "（空）" : currentDisplay));
                        continue;
                    }

                    if (string.Equals(current, defaultValue, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // 与 Transfer 同一条守卫：源（当前所在目录）本身是重解析点时，复制会跟进去、
                    // 删除会删掉链接指向的真实数据。跳过该项并告警。
                    if (IsReparsePoint(current))
                    {
                        AppendWarning("已跳过重解析点源目录（junction/符号链接）：" + currentDisplay);
                        continue;
                    }

                    // 默认路径落在源目录内部时同样会自我无限复制。
                    if (IsSameOrUnder(defaultValue, current))
                    {
                        LastError = "默认路径位于当前目录之内，已中止恢复：" + current;
                        _statusCallback(LastError);
                        return false;
                    }

                    _statusCallback(Strings.StatusRestoring);
                    // 记录转移前所在的目标根，用于恢复后清理（不能用恢复后的默认路径推导）。
                    string movedRoot = ExtractRoot(current);
                    if (!string.IsNullOrEmpty(movedRoot))
                    {
                        movedRoots.Add(movedRoot);
                    }

                    bool existed = Directory.Exists(current);
                    if (existed)
                    {
                        CopyDirectoryRecursive(current, defaultValue, current, skippedReparseDirectories, skippedReparseFiles);
                    }

                    // 当前目录列表不含 Environment 项，以下分支为兼容该注册表写法保留，正常流程不会进入。
                    if (!isEnvironment && !string.Equals(item.ValueName, "TEMP", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteRegistryValue(ShellFoldersKey, item.ValueName, defaultValue, RegistryValueKind.String);
                    }
                    WriteRegistryValue(registryKey, item.ValueName, item.DefaultPathRaw, RegistryValueKind.ExpandString);

                    if (SystemService.IsAboveWin61() && !string.IsNullOrEmpty(item.GuidName))
                    {
                        if (isEnvironment)
                        {
                            // TEMP 项：HKCU\Environment\TEMP 与 TMP 都写回默认路径，不走 RegDelete。
                            WriteRegistryValue(registryKey, item.GuidName, item.DefaultPathRaw, RegistryValueKind.ExpandString);
                        }
                        else if (!string.Equals(item.GuidName, "TMP", StringComparison.OrdinalIgnoreCase))
                        {
                            DeleteRegistryValue(UserShellFoldersKey, item.GuidName);
                        }
                        else
                        {
                            WriteRegistryValue(EnvironmentKey, "TMP", item.DefaultPathRaw, RegistryValueKind.ExpandString);
                        }
                    }

                    SetSystemAttribute(defaultValue);
                    // 与 Transfer 同源：恢复回去的目录同样要有一份直接中文名，否则在系统不再把该路径
                    // 当"已知文件夹"的机器上（见 Transfer 里的实测说明）会显示成 Favorites 这类英文目录名。
                    WriteFolderDisplayName(defaultValue, GetStandardFolderName(item.ValueName));

                    if (existed)
                    {
                        if (IsSafeDeleteTarget(current))
                        {
                            Thread.Sleep(50);
                            ClearReadOnlyRecursive(current);
                            // 同 Transfer：树内的 junction 会让 Directory.Delete(current, true) 抛异常，
                            // 这里同样先摘除链接再删树。
                            DeleteTreeSafely(current);
                        }
                        else
                        {
                            AppendWarning("已跳过删除不安全的源目录：" + current);
                        }
                    }

                    item.SetCurrentPathQuiet(defaultValue);
                    changed = true;
                }
                catch (Exception ex)
                {
                    LastError = "操作失败：" + ex.Message;
                    _statusCallback(LastError);
                    return false;
                }
            }

            AppendReparseSkipWarning(skippedReparseDirectories, skippedReparseFiles);

            if (changed)
            {
                CleanupMovedRoots(movedRoots);
                try
                {
                    SystemService.KillExplorer();
                }
                catch (Exception ex)
                {
                    AppendWarning("收尾清理未完成：" + ex.Message);
                }
            }

            return changed;
        }

        /// <summary>写入转移目标根目录的 Desktop.ini（仅当别名变化时）。</summary>
        public void WriteDesktopIni(string destination, string cnDiy)
        {
            try
            {
                if (string.IsNullOrEmpty(destination))
                {
                    return;
                }
                Directory.CreateDirectory(destination);
                string iniPath = Path.Combine(destination, "Desktop.ini");
                string existing = ConfigService.ReadIni(iniPath, ".ShellClassInfo", "LocalizedResourceName", string.Empty);
                // 除值不同外，编码不被 Explorer 采纳（UTF-8 / UTF-16 BE）时也要重写，否则自定义名称不生效。
                bool encodingOk = ConfigService.IsDesktopIniEncodingSupported(iniPath);
                if (!string.Equals(existing, cnDiy, StringComparison.Ordinal) || !encodingOk)
                {
                    Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    values["LocalizedResourceName"] = cnDiy;
                    values["IconResource"] = "%SystemRoot%\\system32\\imageres.dll,169";
                    ConfigService.WriteIniValues(iniPath, ".ShellClassInfo", values);
                    File.SetAttributes(iniPath, FileAttributes.Archive | FileAttributes.Hidden | FileAttributes.System);
                }

                // 别名能否显示还取决于目录本身是否带 System/ReadOnly 属性（实测无特殊属性时不生效）。
                // 本次没写 ini 时同样要检查，否则会出现“配置正确但名字不显示”且没有任何提示。
                if (!IsDirectoryMarked(destination))
                {
                    AppendWarning("目标目录缺少系统/只读属性，自定义名称可能不显示：" + destination);
                }
            }
            catch (Exception ex)
            {
                AppendWarning("Desktop.ini 写入失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 已知文件夹在资源管理器里的中文名。键为注册表值名（与 DirectoryItem.ValueName 一致）。
        /// 刻意不使用 DirectoryItem.Name（"我的文档""下载目录"），那是本程序的界面文案，与资源管理器里的
        /// 显示名（"文档""下载"）并不相同，写进 desktop.ini 反而会让用户觉得名字被改了。
        /// 认不出的值名返回 null，调用方跳过——不做猜测性改名。
        /// </summary>
        private static string GetStandardFolderName(string valueName)
        {
            if (string.IsNullOrEmpty(valueName))
            {
                return null;
            }
            if (string.Equals(valueName, "Desktop", StringComparison.OrdinalIgnoreCase))
            {
                return "桌面";
            }
            if (string.Equals(valueName, "Personal", StringComparison.OrdinalIgnoreCase))
            {
                return "文档";
            }
            if (string.Equals(valueName, "Favorites", StringComparison.OrdinalIgnoreCase))
            {
                return "收藏夹";
            }
            if (string.Equals(valueName, "My Pictures", StringComparison.OrdinalIgnoreCase))
            {
                return "图片";
            }
            if (string.Equals(valueName, "My Music", StringComparison.OrdinalIgnoreCase))
            {
                return "音乐";
            }
            if (string.Equals(valueName, "My Video", StringComparison.OrdinalIgnoreCase))
            {
                return "视频";
            }
            // 下载目录在新版系统上以 GUID 作为值名，旧写法为 "Downloads"。
            if (string.Equals(valueName, "Downloads", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(valueName, "{374DE290-123F-4565-9164-39C4925E467B}", StringComparison.OrdinalIgnoreCase))
            {
                return "下载";
            }
            return null;
        }

        /// <summary>
        /// 给目录写一份"直接中文名"的 Desktop.ini，并确保目录带 System 属性（否则 Explorer 不采纳）。
        /// 只在现有值是系统资源引用（以 @ 开头）或为空时才写：用户自己设过的直接名字一律保留。
        /// 这样转移/恢复后的目录名不再依赖 shell32 的资源 ID，换系统版本或换语言都不会退化成英文。
        ///
        /// 【只在中文系统上写】写进去的是硬编码中文（"文档""收藏夹"）。若在英文/日文等系统上照写，
        /// 用户会看到中文字符串盖住了本该是 Documents / ドキュメント 的名字——那比原来的资源 ID
        /// 退化更糟（资源 ID 至少会按系统语言解析，多数能正确显示）。所以非中文系统一律不动，
        /// 保留原有的 "@…shell32.dll,-xxxx"，交给 Explorer 自己按语言解析。
        /// </summary>
        private void WriteFolderDisplayName(string target, string displayName)
        {
            if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(displayName) || !Directory.Exists(target))
            {
                return;
            }
            string uiLanguage = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            if (!string.Equals(uiLanguage, "zh", StringComparison.OrdinalIgnoreCase))
            {
                // 非中文系统：不写硬编码中文名，保留系统原有的本地化资源引用。
                return;
            }
            try
            {
                string iniPath = Path.Combine(target, "Desktop.ini");
                string existing = ConfigService.ReadIni(iniPath, ".ShellClassInfo", "LocalizedResourceName", string.Empty);
                // 已是直接名字（用户自定义、或本程序先前写过）：不动。
                if (!string.IsNullOrEmpty(existing) && !existing.TrimStart().StartsWith("@", StringComparison.Ordinal))
                {
                    return;
                }
                if (string.Equals(existing, displayName, StringComparison.Ordinal))
                {
                    return;
                }
                Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                values["LocalizedResourceName"] = displayName;
                // 只改这一个键：IconResource、InfoTip 等原有内容与键顺序都会保留。
                ConfigService.WriteIniValues(iniPath, ".ShellClassInfo", values);
                File.SetAttributes(iniPath, FileAttributes.Archive | FileAttributes.Hidden | FileAttributes.System);
                SetSystemAttribute(target);
            }
            catch (Exception ex)
            {
                // 名字显示不全是观感问题，不该让整次转移失败；记一条告警即可。
                AppendWarning("目录显示名写入失败：" + target + "（" + ex.Message + "）");
            }
        }

        /// <summary>
        /// 递归复制目录并覆盖同名文件。文件的时间戳与属性按源文件回填，
        /// 与资源管理器复制文件的表现一致。
        /// </summary>
        private static void CopyDirectoryRecursive(string source, string target)
        {
            // 兼容只关心"复制结果"的调用方（测试脚本按两参数反射调用）：不收集告警，跳过的链接只是不复制。
            CopyDirectoryRecursive(source, target, source, null, null);
        }

        /// <summary>
        /// 递归复制目录并覆盖同名文件。文件的时间戳与属性按源文件回填，与资源管理器复制文件的表现一致。
        /// 碰到重解析点（junction / 符号链接）时【跳过并记录】，既不跟随、也不中止：
        /// 跟随会造成递归环或同一份真实数据被复制多份，但"中止"会让默认带 My Music / My Pictures /
        /// My Videos 三个兼容链接的"文档"目录必然转移失败（Windows 给每个用户都建了这三个链接）。
        /// </summary>
        /// <param name="source">源目录。</param>
        /// <param name="target">目标目录。</param>
        /// <param name="displayRoot">本次复制的源根目录，仅用于把跳过的链接换算成便于阅读的相对路径。</param>
        /// <param name="skippedDirectories">被跳过的目录级重解析点收集器，可为 null。</param>
        /// <param name="skippedFiles">被跳过的文件级重解析点收集器，可为 null。</param>
        private static void CopyDirectoryRecursive(
            string source, string target, string displayRoot, IList<string> skippedDirectories, IList<string> skippedFiles)
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source))
            {
                string fileTarget = Path.Combine(target, Path.GetFileName(file));
                // 先取属性再复制：复制可能抛异常，而 catch 分支需要知道它是不是重解析点。
                // 悬空的文件链接取属性不会抛（实测 probe_dangling_filelink.ps1）。
                bool isReparsePoint = (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0;
                try
                {
                    CopyFilePreservingMetadata(file, fileTarget);
                }
                catch (Exception)
                {
                    // 普通文件复制失败仍旧中止整次操作（保持既有语义）；只有重解析点降级为"跳过 + 告警"，
                    // 免得一个悬空的文件链接让整个目录都转移不了。
                    if (!isReparsePoint)
                    {
                        throw;
                    }
                    if (skippedFiles != null)
                    {
                        skippedFiles.Add(ToDisplayPath(displayRoot, file));
                    }
                }
            }
            foreach (string directory in Directory.GetDirectories(source))
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                {
                    // 目录级重解析点：不复制、不递归、不抛异常，只记一条待聚合的告警。
                    // 链接本身在目标里不会被重建——它指向的真实目录往往会被同一个程序按项目转移/删除，
                    // 重建出来也是悬空链接；用户需要的是数据，不是链接。
                    if (skippedDirectories != null)
                    {
                        skippedDirectories.Add(ToDisplayPath(displayRoot, directory));
                    }
                    continue;
                }
                CopyDirectoryRecursive(directory, Path.Combine(target, Path.GetFileName(directory)),
                    displayRoot, skippedDirectories, skippedFiles);
            }
            PreserveDirectoryMetadata(source, target);
        }

        /// <summary>
        /// 把被跳过的重解析点累加成一条告警（没有跳过时不产生告警）。
        /// 文案形如：已跳过 3 个重解析点目录（junction/符号链接），其内容未复制：
        /// Documents\My Music、Documents\My Pictures、Documents\My Videos；链接本身不会在目标重建
        /// </summary>
        private void AppendReparseSkipWarning(IList<string> skippedDirectories, IList<string> skippedFiles)
        {
            string text = BuildReparseSkipWarning(skippedDirectories, skippedFiles);
            if (text != null)
            {
                AppendWarning(text);
            }
        }

        /// <summary>生成"已跳过 N 个重解析点…"告警文案；两个清单都为空时返回 null。</summary>
        private static string BuildReparseSkipWarning(IList<string> skippedDirectories, IList<string> skippedFiles)
        {
            int directoryCount = skippedDirectories == null ? 0 : skippedDirectories.Count;
            int fileCount = skippedFiles == null ? 0 : skippedFiles.Count;
            if (directoryCount == 0 && fileCount == 0)
            {
                return null;
            }

            string head;
            if (directoryCount > 0 && fileCount > 0)
            {
                head = "已跳过 " + directoryCount + " 个重解析点目录、" + fileCount
                    + " 个重解析点文件（junction/符号链接），其内容未复制：";
            }
            else if (directoryCount > 0)
            {
                head = "已跳过 " + directoryCount + " 个重解析点目录（junction/符号链接），其内容未复制：";
            }
            else
            {
                head = "已跳过 " + fileCount + " 个重解析点文件（junction/符号链接），其内容未复制：";
            }

            List<string> all = new List<string>();
            if (skippedDirectories != null)
            {
                all.AddRange(skippedDirectories);
            }
            if (skippedFiles != null)
            {
                all.AddRange(skippedFiles);
            }

            string text = head + SummarizePathList(all);
            if (directoryCount > 0)
            {
                // 用户很容易以为"只是没拷，文件夹还在"。实际上链接整个不会出现在目标里
                // （链接指向的真实目录往往会被同一个程序按项目转移/删除，重建出来也是悬空链接）。
                text = text + "；链接本身不会在目标重建";
            }
            return text;
        }

        /// <summary>
        /// 把路径清单拼成一句话：最多列 5 条、单条最多 60 字符，超出部分用"等 N 个"收尾。
        /// 告警最终显示在完成弹窗里，太长会把弹窗撑出屏幕。
        /// </summary>
        private static string SummarizePathList(IList<string> paths)
        {
            const int maxShown = 5;
            const int maxItemLength = 60;
            StringBuilder builder = new StringBuilder();
            int shown = 0;
            foreach (string path in paths)
            {
                if (shown >= maxShown)
                {
                    break;
                }
                string text = path ?? string.Empty;
                if (text.Length > maxItemLength)
                {
                    text = text.Substring(0, maxItemLength - 1) + "…";
                }
                if (shown > 0)
                {
                    builder.Append("、");
                }
                builder.Append(text);
                shown++;
            }
            if (paths.Count > shown)
            {
                builder.Append(" 等 " + paths.Count + " 个");
            }
            return builder.ToString();
        }

        /// <summary>
        /// 把路径换算成"源目录名\相对路径"的短写法，例如 Documents\My Music、我的文档\My Music。
        /// 不在源根之下（理论上不会发生）时返回原路径。
        /// </summary>
        private static string ToDisplayPath(string displayRoot, string path)
        {
            if (string.IsNullOrEmpty(displayRoot))
            {
                return path;
            }
            string root = displayRoot.TrimEnd('\\');
            string relative = path;
            if (path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            {
                relative = path.Substring(root.Length + 1);
            }
            string rootName = Path.GetFileName(root);
            return string.IsNullOrEmpty(rootName) ? relative : rootName + "\\" + relative;
        }

        /// <summary>
        /// 目录本身是否为重解析点（junction / 符号链接 / 其它 reparse tag）。
        /// 判定失败一律返回 false：调用方只把它当作"额外的跳过条件"，不该因判定失败而中止操作。
        /// 注意 Directory.Exists 对悬空目录链接返回 true（实测），所以这里不依赖它跟随目标。
        /// </summary>
        private static bool IsReparsePoint(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            try
            {
                if (!Directory.Exists(path))
                {
                    return false;
                }
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 复制单个文件：目标为只读时先摘掉只读位，复制后回填时间戳与属性。
        /// 文件级重解析点（符号链接 / OneDrive 等云盘占位文件）刻意【保持原样复制目标内容】，
        /// 与目录级"跳过"不同，理由：
        ///   1) 云盘占位文件本身也是重解析点，跳过等于不复制用户的真实文件，而随后源目录会被删除；
        ///   2) 文件链接不可能构成目录环，没有递归风险，复制内容是安全的；
        ///   3) 末尾统一清掉 ReparsePoint 位，副本落成普通文件，不会被后续逻辑误判为链接。
        /// 唯一的例外是"复制失败"：悬空的文件链接（目标已不存在）会让 File.Copy 抛异常，
        /// 由调用方 CopyDirectoryRecursive 降级为"跳过 + 告警"，而不是中止整次操作。
        /// </summary>
        private static void CopyFilePreservingMetadata(string source, string target)
        {
            if (File.Exists(target))
            {
                FileAttributes targetAttributes = File.GetAttributes(target);
                if ((targetAttributes & FileAttributes.ReadOnly) != 0)
                {
                    // 只读文件无法被覆盖写入，重试场景会在这里失败。
                    File.SetAttributes(target, targetAttributes & ~FileAttributes.ReadOnly);
                }
            }

            File.Copy(source, target, true);

            // 时间戳与属性只影响观感，回填失败不应中断已成功的文件复制。
            try
            {
                File.SetCreationTimeUtc(target, File.GetCreationTimeUtc(source));
                File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
                File.SetLastAccessTimeUtc(target, File.GetLastAccessTimeUtc(source));
                // 不复制 ReparsePoint：副本是普通文件，带上该标记会被误判为链接。
                File.SetAttributes(target, File.GetAttributes(source) & ~FileAttributes.ReparsePoint);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>把目录的修改时间与隐藏/系统/只读属性同步到副本，需在子项复制完成后调用。</summary>
        private static void PreserveDirectoryMetadata(string source, string target)
        {
            try
            {
                Directory.SetCreationTimeUtc(target, Directory.GetCreationTimeUtc(source));
                Directory.SetLastWriteTimeUtc(target, Directory.GetLastWriteTimeUtc(source));
                FileAttributes keep = File.GetAttributes(source)
                    & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);
                if (keep != 0)
                {
                    File.SetAttributes(target, File.GetAttributes(target) | keep);
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// 删除整棵目录树，绝不跟随树内的重解析点。
        /// 实测结论（.NET Framework 4.8 / CLR 4.0.30319.42000，Windows 10.0.26300，脚本
        /// analysis_output/probe_delete_reparse_framework.ps1、probe_delete_reparse_files.ps1、
        /// probe_delete_reparse2.ps1 三份独立测量结果一致）：
        ///   1) Directory.Delete(path, true) 遇到【目录符号链接】时删的是链接本身，链接目标里的
        ///      哨兵文件与子目录全部完好 —— 不会跟随，这一点是安全的；
        ///   2) 但遇到【junction】（IO_REPARSE_TAG_MOUNT_POINT）时会抛 IOException
        ///      （HRESULT 0x80070057 = ERROR_INVALID_PARAMETER）并留下半删的源树。
        ///      此时复制与注册表都已生效，用户却收到"操作失败"，等于"文档里有 junction 就转移失败"；
        ///   3) 【文件级符号链接】由 Directory.Delete 自行按链接删除，目标数据完好。
        /// 所以顺序是"先自己摘掉树内所有重解析点（只删链接本身，不递归），再做普通整树删除"：
        /// 既不跟随链接，也不会因为 junction 而失败。顺序不能颠倒——先调 Directory.Delete 就先撞上 2)。
        /// 个别链接摘不掉（被占用 / 无权限）时只告警、不抛异常：此时源目录会残留一部分，但复制与注册表
        /// 都已生效，报"操作失败"只会让用户以为整个转移失败，残留内容由用户在告警提示下手动清理。
        /// </summary>
        private void DeleteTreeSafely(string path)
        {
            // 本方法是所有"删源"路径的唯一出口，根目录自身的只读位在这里再兜一次：
            // 整树的只读位由调用方的 ClearReadOnlyRecursive 负责，但它曾经漏掉根目录自身，
            // 而根目录只读（收藏夹的默认属性）足以让下面的 Directory.Delete 抛"访问被拒绝"。
            // 只清根、不遍历整树，幂等，成本可忽略；以后有人直接调用本方法也不会踩同一个坑。
            try
            {
                FileAttributes rootAttributes = File.GetAttributes(path);
                if ((rootAttributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, rootAttributes & ~FileAttributes.ReadOnly);
                }
            }
            catch (Exception)
            {
                // 清不掉就交给下面的 Directory.Delete 如实报错。
            }

            List<ReparseRemovalFailure> failures = new List<ReparseRemovalFailure>();
            RemoveReparsePointsRecursive(path, failures);
            if (failures.Count == 0)
            {
                Directory.Delete(path, true);
                return;
            }

            // 有链接没摘掉：整树删除必然在这些链接上失败（见上面的第 2 条），降级为告警而不是 LastError。
            try
            {
                Directory.Delete(path, true);
            }
            catch (Exception)
            {
                // 忽略：此刻的异常只是"上一步没摘掉"的后果，用它归因会得到"参数错误"之类与真实原因
                // （被占用 / 权限不足）无关的措辞，反而误导用户。真实原因取自摘链接时的异常。
            }

            List<string> display = new List<string>();
            foreach (ReparseRemovalFailure failure in failures)
            {
                display.Add(ToDisplayPath(path, failure.Path));
            }
            AppendWarning("已跳过无法删除的重解析点（" + DescribeLinkFailure(failures[0].Error)
                + "），源目录未删除干净，请手动清理：" + SummarizePathList(display));
        }

        /// <summary>
        /// 把"链接摘不掉"的异常翻成一句人话。不能直接贴 Windows 的原始措辞：
        /// "（被占用或无权限）"配上系统给的"参数错误。"会自相矛盾（junction 删不掉时报的就是它）。
        /// 归因顺序：HResult 链上的真实 Win32 码 → 异常类型 → 本地化消息关键字 → 错误码兜底。
        /// 为什么需要第三层：实测（.NET Framework 4.8 / CLR 4.0.30319.42000）`Directory.Delete(link,false)`
        /// 删链接失败时只抛 `IOException`，HResult 固定是 0x80131620（COR_E_IO），既没有内层异常，
        /// Win32 码也只有本地化消息里（"对路径…的访问被拒绝。"）。只按 HResult 归因，绝大多数真实
        /// 场景都会退化成"错误码 0x1620"，对用户毫无意义。
        /// </summary>
        private static string DescribeLinkFailure(Exception ex)
        {
            if (ex == null)
            {
                return "原因不明";
            }

            Exception current = ex;
            while (current != null)
            {
                string reason = DescribeWin32Code(current.HResult & 0xFFFF);
                if (reason != null)
                {
                    return reason;
                }
                Win32Exception win32 = current as Win32Exception;
                if (win32 != null)
                {
                    reason = DescribeWin32Code(win32.NativeErrorCode);
                    if (reason != null)
                    {
                        return reason;
                    }
                }
                current = current.InnerException;
            }

            if (ex is UnauthorizedAccessException)
            {
                return "权限不足";
            }

            string message = ex.Message ?? string.Empty;
            if (ContainsAny(message, new string[] { "拒绝访问", "访问被拒绝", "access is denied" }))
            {
                return "权限不足";
            }
            if (ContainsAny(message, new string[] { "另一进程", "正在使用", "being used", "in use" }))
            {
                return "文件被占用";
            }
            if (ContainsAny(message, new string[] { "参数错误", "invalid parameter" }))
            {
                return "无法按链接方式删除";
            }
            return "错误码 0x" + (ex.HResult & 0xFFFF).ToString("X4");
        }

        /// <summary>已知的 Win32 错误码 → 中文短语；不认识时返回 null 交给调用方继续找或回落到错误码。</summary>
        private static string DescribeWin32Code(int code)
        {
            switch (code)
            {
                case 0x20: // ERROR_SHARING_VIOLATION
                case 0x21: // ERROR_LOCK_VIOLATION
                    return "文件被占用";
                case 0x05: // ERROR_ACCESS_DENIED
                    return "权限不足";
                case 0x57: // ERROR_INVALID_PARAMETER：junction 无法按链接方式直接删除
                    return "无法按链接方式删除";
                default:
                    return null;
            }
        }

        /// <summary>文本是否包含任一关键字（忽略大小写）。</summary>
        private static bool ContainsAny(string text, string[] keywords)
        {
            foreach (string keyword in keywords)
            {
                if (text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>一条"摘不掉的重解析点"记录：路径 + 导致失败的真实异常（用于归因）。</summary>
        private sealed class ReparseRemovalFailure
        {
            /// <summary>链接本身的完整路径。</summary>
            public string Path { get; private set; }

            /// <summary>删除该链接时抛出的异常。</summary>
            public Exception Error { get; private set; }

            public ReparseRemovalFailure(string path, Exception error)
            {
                Path = path;
                Error = error;
            }
        }

        /// <summary>
        /// 递归摘除目录树内的重解析点：只删链接本身，绝不进入链接目标。
        /// 属性是"每个链接各自一份"的（实测：给链接设只读不会影响目标，反之亦然），所以这里清只读位、
        /// 删链接都不会碰到目标数据；但【只读的链接无法删除】（实测抛 IOException），必须先清位。
        /// 单个链接摘不掉时记进 failures 继续处理同级与更深层的项，由 DeleteTreeSafely 统一告警。
        /// 取属性也放在 try 里：单个条目取不到属性不该让整次转移走"操作失败"，
        /// 与"个别链接摘不掉只降级告警"是同一个意图。
        /// </summary>
        private static void RemoveReparsePointsRecursive(string path, IList<ReparseRemovalFailure> failures)
        {
            foreach (string file in Directory.GetFiles(path))
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(file);
                }
                catch (Exception)
                {
                    // 取不到属性就判断不出它是不是链接，也就不该动它；真删不掉时由 Directory.Delete 如实报出。
                    continue;
                }
                if ((attributes & FileAttributes.ReparsePoint) == 0)
                {
                    continue;
                }
                try
                {
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                    }
                    // File.Delete 对符号链接删的是链接，不会删除它指向的文件（实测，见类注释里的脚本）。
                    File.Delete(file);
                }
                catch (Exception ex)
                {
                    if (failures != null)
                    {
                        failures.Add(new ReparseRemovalFailure(file, ex));
                    }
                }
            }
            foreach (string directory in Directory.GetDirectories(path))
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(directory);
                }
                catch (Exception ex)
                {
                    // 取不到属性就判断不出它是不是链接：递归进去有跟随链接的风险，只能整棵跳过，
                    // 并记进 failures，否则用户只会看到源目录莫名残留、没有任何解释。
                    if (failures != null)
                    {
                        failures.Add(new ReparseRemovalFailure(directory, ex));
                    }
                    continue;
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    try
                    {
                        if ((attributes & FileAttributes.ReadOnly) != 0)
                        {
                            File.SetAttributes(directory, attributes & ~FileAttributes.ReadOnly);
                        }
                        // 非递归删除 = 只删链接本身，不会进入目标（实测 probe_delete_reparse_framework.ps1）。
                        Directory.Delete(directory, false);
                    }
                    catch (Exception ex)
                    {
                        if (failures != null)
                        {
                            failures.Add(new ReparseRemovalFailure(directory, ex));
                        }
                    }
                    continue;
                }
                RemoveReparsePointsRecursive(directory, failures);
            }
        }

        /// <summary>
        /// 删除目录前清除整棵树的只读位：只读的文件、只读的子目录、以及【目录自身】都会让
        /// Directory.Delete 拒绝删除（错误信息是"对路径…的访问被拒绝。"）。
        /// 单个条目取不到属性 / 改不了属性时跳过它继续清理其余项，不让一个受限条目中断整棵树。
        /// 这里刻意不额外产生告警：真删不掉时随后的 Directory.Delete 会抛异常并走 LastError（失败弹窗），
        /// 那条路径上 Warning 根本不会被显示，加了也只是死代码。
        ///
        /// 【曾经漏掉根目录自身】本方法原先只遍历 GetFiles / GetDirectories 拿到的子项，path 自己的
        /// ReadOnly 位从来没有被清过。而 Windows 默认就把"收藏夹"建成只读目录（desktop.ini 的自定义
        /// 图标需要），于是"转移收藏夹"必然报"操作失败：对路径…的访问被拒绝。"——此时复制与注册表
        /// 都已生效，属于误报失败。实测（analysis_output 下的只读目录探针，CLR 4.0.30319.42000）：
        ///   目录自身只读 → Directory.Delete(path, true) 抛 IOException 0x80131620"访问被拒绝"；
        ///   先清掉根目录的只读位再删 → 删除成功。
        /// 所以循环结束后必须把 path 自己也过一遍。
        /// </summary>
        private static void ClearReadOnlyRecursive(string path)
        {
            foreach (string file in Directory.GetFiles(path))
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(file);
                    // 重解析点只处理链接本身，不跟随目标。
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                    }
                }
                catch (Exception)
                {
                    // 跳过该条目：清不掉只读位不是致命问题，删不掉会由 Directory.Delete 如实报出。
                }
            }
            foreach (string directory in Directory.GetDirectories(path))
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(directory);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }
                    ClearReadOnlyRecursive(directory);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(directory, attributes & ~FileAttributes.ReadOnly);
                    }
                }
                catch (Exception)
                {
                    // 同上：取不到属性 / 改不了属性就跳过这一项。
                }
            }
            // 最后清 path 自身：上面的两个循环只处理子项，漏掉这一句就会在"源目录本身是只读"时
            // 让随后的 Directory.Delete 报"访问被拒绝"（收藏夹正是这种目录）。
            // 递归调用时子目录也会各自走到这里，所以整棵树（含根）都被覆盖到。
            try
            {
                FileAttributes rootAttributes = File.GetAttributes(path);
                if ((rootAttributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, rootAttributes & ~FileAttributes.ReadOnly);
                }
            }
            catch (Exception)
            {
                // 同子项：清不掉不在这里报，删不掉时由 DeleteTreeSafely / Directory.Delete 如实抛出。
            }
        }

        /// <summary>
        /// 删除源目录前的安全守卫：拒绝盘符根、系统/用户保留目录及其祖先目录。
        /// 正常数据目录（C:\Users\&lt;u&gt;\Documents、D:\UserData\Documents、D:\Docs）全部放行。
        /// </summary>
        private static bool IsSafeDeleteTarget(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            string full;
            try
            {
                full = Path.GetFullPath(path).TrimEnd('\\');
            }
            catch (Exception)
            {
                return false;
            }
            if (full.Length == 0)
            {
                return false;
            }
            string root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
            {
                return false;
            }
            if (string.Equals(full, root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                // 盘符根，例如 D:\
                return false;
            }
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string appData = string.IsNullOrEmpty(userProfile) ? string.Empty : Path.Combine(userProfile, "AppData");
            string[] reserved = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                userProfile,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                appData
            };
            foreach (string item in reserved)
            {
                if (string.IsNullOrEmpty(item))
                {
                    continue;
                }
                string rr = item.TrimEnd('\\');
                if (string.Equals(full, rr, StringComparison.OrdinalIgnoreCase))
                {
                    // 等于保留目录本身
                    return false;
                }
                if (rr.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    // full 是保留目录的祖先，例如 C:\Users
                    return false;
                }
            }

            // 系统目录内部没有任何合法的个人文档目录，一律拒绝：
            // 源路径完全由注册表决定，只拦住目录本身不足以防止误删（例如 C:\Windows\Fonts）。
            string[] forbiddenTrees = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                appData
            };
            foreach (string item in forbiddenTrees)
            {
                if (string.IsNullOrEmpty(item))
                {
                    continue;
                }
                string tt = item.TrimEnd('\\');
                if (full.StartsWith(tt + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    // 位于系统目录或 AppData 之内
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 路径是否为盘符根（D:\、D:、D:/）或 UNC 共享根（\\server\share、\\server\share\）。
        /// 这类路径作为"源目录"没有任何合法含义：从中复制等于复制整个卷或整个共享。
        /// 空/空白路径以及无法解析的路径同样视为不安全（返回 true），由调用方跳过。
        /// 注意不能用 Directory.Exists 判断：Directory.Exists("D:") 返回 true（指该盘的当前目录）。
        /// 判定按"归一化后再比较"进行，所以 \\server\share\sub\..、\\?\UNC\server\share 等
        /// 等价写法同样被拦住，而不是只认字面写法。
        /// </summary>
        private static bool IsVolumeOrShareRoot(string path)
        {
            if (path == null)
            {
                return true;
            }
            string trimmed = path.Trim();
            if (trimmed.Length == 0)
            {
                return true;
            }

            // 1) 先还原扩展长度写法：\\?\UNC\server\share → \\server\share，\\?\D:\x → D:\x。
            // 不还原会有两个漏洞：\\?\UNC\server\share 会被当成"段数很多的 UNC 路径"放行；
            // \\?\ 前缀还会让 GetFullPath 跳过 "." / ".." 归一化，于是
            // \\?\UNC\server\share\sub\.. 也能绕过。
            bool hadExtendedPrefix = false;
            if (trimmed.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = @"\\" + trimmed.Substring(8);
                hadExtendedPrefix = true;
            }
            else if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                trimmed = trimmed.Substring(4);
                hadExtendedPrefix = true;
            }

            // 2) 设备型长路径（\\?\Volume{GUID}、\\?\GLOBALROOT\Device\...、\\?\PhysicalDrive0）：
            // 剥离前缀后既不是盘符也不是 UNC，说明原本就不是文件系统目录，判不了 → 按不安全处理。
            // 不能让它落到下面的相对路径解析上（那会把 "Volume{GUID}" 拼到当前工作目录后面）。
            if (hadExtendedPrefix
                && !(trimmed.Length >= 2 && trimmed[1] == ':' && char.IsLetter(trimmed[0]))
                && !trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return true;
            }

            // 3) 折叠多余的前导分隔符：4 个反斜杠的 \\\\server\\share 归一化后是 \\\server\share（3 个），
            // 与共享根 \\server\share 差一个前缀会被漏判。合法路径最多只有 2 个前导分隔符。
            while (trimmed.Length > 2
                && (trimmed[0] == '\\' || trimmed[0] == '/')
                && (trimmed[1] == '\\' || trimmed[1] == '/')
                && (trimmed[2] == '\\' || trimmed[2] == '/'))
            {
                trimmed = trimmed.Substring(1);
            }

            // 4) 相对路径判定不了，一律按不安全处理："."、".."、"sub\.." 归一化后会变成
            // "真实存在的工作目录"，放行等于把程序所在目录整棵复制走；未展开的环境变量
            // （"%FOO%\Documents"，变量不存在时 ExpandEnvironmentVariables 原样保留）也走这里。
            // IsPathRooted 对非法字符会抛异常，同样按不安全处理。
            bool rooted;
            try
            {
                rooted = Path.IsPathRooted(trimmed);
            }
            catch (Exception)
            {
                return true;
            }
            if (!rooted)
            {
                return true;
            }

            // 5) 盘符根必须先于 GetFullPath 判定："D:" 是盘符相对路径，GetFullPath("D:") 会按该盘
            // 当前目录展开（实测为 D:\UserData\...），展开之后就不再是卷根了。
            if (trimmed.Length == 2 && trimmed[1] == ':' && char.IsLetter(trimmed[0]))
            {
                return true;
            }

            string full;
            try
            {
                // 6) 归一化 "." / ".."：\\server\share\sub\.. 归一后就是 \\server\share。
                full = Path.GetFullPath(trimmed).TrimEnd('\\', '/');
            }
            catch (Exception)
            {
                // "\\server"（只有主机名没有共享名）这类写法 GetFullPath 会抛异常：
                // 判定不了就不动，视作不安全。
                return true;
            }

            if (full.Length == 0)
            {
                return true;
            }
            // "D:\" 归一化并去尾分隔符后是 "D:"。
            if (full.Length == 2 && full[1] == ':' && char.IsLetter(full[0]))
            {
                return true;
            }

            // 7) 归一化后的路径等于它自己的根，即盘符根（根为 "D:\"）或共享根（根为 "\\server\share"）。
            // 普通目录的根一定更短，天然不等，因此 D:\Docs、\\server\share\sub 之类正常放行。
            string root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
            {
                // 没有根可言（例如 "\\?"），同样判定不了，按不安全处理。
                return true;
            }
            return string.Equals(full, root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// child 是否等于 parent 或位于 parent 之内。用于阻止"目标落在源目录内部"导致自我无限复制。
        /// </summary>
        private static bool IsSameOrUnder(string child, string parent)
        {
            if (string.IsNullOrEmpty(child) || string.IsNullOrEmpty(parent))
            {
                return false;
            }
            string c;
            string p;
            try
            {
                c = Path.GetFullPath(child).TrimEnd('\\');
                p = Path.GetFullPath(parent).TrimEnd('\\');
            }
            catch (Exception)
            {
                return false;
            }
            if (string.Equals(c, p, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return c.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>为目录追加 +S 属性。</summary>
        private static void SetSystemAttribute(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                return;
            }
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.System) == 0)
            {
                File.SetAttributes(path, attributes | FileAttributes.System);
            }
        }

        /// <summary>
        /// 目录是否带 System 或 ReadOnly 属性。Desktop.ini 的 LocalizedResourceName 只在这两种属性
        /// 之一存在时生效（实测：无特殊属性显示真实目录名，加上 System 后立即生效）。
        /// </summary>
        private static bool IsDirectoryMarked(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                return false;
            }
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                return (attributes & (FileAttributes.System | FileAttributes.ReadOnly)) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>清理本次恢复涉及的全部目标根：一个根的清理失败不影响其它根。</summary>
        private void CleanupMovedRoots(HashSet<string> roots)
        {
            foreach (string root in roots)
            {
                try
                {
                    CleanupUserFolder(root, Environment.UserName);
                }
                catch (Exception ex)
                {
                    AppendWarning("收尾清理未完成：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 清理目标根下的用户名子目录：仅当其中没有文件、且只可能剩下 Desktop.ini 时删除。
        /// </summary>
        private static void CleanupUserFolder(string root, string userName)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(userName) || root.Length < 3)
            {
                return;
            }
            // 删除起点必须是本地盘符下的普通目录：
            //   UNC（\\server\share…）与设备路径（\\?\Volume…）上的 Directory.Delete 删的是远端/设备内容，
            //   不可控；盘符根（D:\）更不能作为起点——Path.Combine("D:\", userName) 会指向 D:\<用户名>。
            // 两种情形一律不清理，宁可不做收尾也不冒删错根的风险。
            if (root[1] != ':' || !char.IsLetter(root[0]) || IsVolumeOrShareRoot(root))
            {
                return;
            }
            // 安全兜底：绝不清理系统盘上的用户目录。
            string systemRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System));
            if (!string.IsNullOrEmpty(systemRoot) &&
                string.Equals(root.Substring(0, 2), systemRoot.Substring(0, 2), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            string userFolder = Path.Combine(root, userName);
            if (!Directory.Exists(userFolder))
            {
                return;
            }

            string[] directories = Directory.GetDirectories(userFolder);
            string[] files = Directory.GetFiles(userFolder);
            bool onlyDesktopIni = files.Length <= 1 &&
                (files.Length == 0 || string.Equals(Path.GetFileName(files[0]), "Desktop.ini", StringComparison.OrdinalIgnoreCase));
            if (directories.Length == 0 && onlyDesktopIni)
            {
                // 同一条只读规则：userFolder 若带 ReadOnly（属性被回填，或用户手工设过），
                // Directory.Delete 会抛"访问被拒绝"，收尾清理白做还多一条"收尾清理未完成"的噪音告警。
                ClearReadOnlyRecursive(userFolder);
                Directory.Delete(userFolder, true);
            }
        }

        /// <summary>
        /// 从完整路径中提取转移时创建的目标根：盘符路径取 X:\第一级目录，
        /// UNC 路径取 \\server\share\第一级目录。只用于收尾清理。
        /// 层级不足、本身就是盘符根/共享根、或认不出形态的写法一律返回空串，由调用方跳过清理。
        /// 不能像旧实现那样按 IndexOf('\\', 3) 切片：
        ///   "D:\"            → 去尾分隔符后长度只剩 2，IndexOf 抛 ArgumentOutOfRangeException；
        ///   "\\srv\share\x"  → 切成 "\\srv"，把主机名当成根，清理阶段会去删 \\srv\用户名（共享被整棵删掉）；
        ///   "\\?\D:\x"       → 切成 "\\?"。
        /// </summary>
        private static string ExtractRoot(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            string trimmed = path.Trim();
            // 与 IsVolumeOrShareRoot 保持一致：先还原扩展长度前缀，否则切出来的根会带 "\\?\"。
            if (trimmed.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = @"\\" + trimmed.Substring(8);
            }
            else if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                trimmed = trimmed.Substring(4);
            }

            trimmed = trimmed.TrimEnd('\\', '/');
            if (trimmed.Length < 2)
            {
                return string.Empty;
            }
            char[] separators = new char[] { '\\', '/' };

            // 盘符路径：X:\第一级\第二级… 至少要两级才推导根。
            // 只有 X:\第一级 时它自己就是最外层（相当于用户手工把目录配成了单级），
            // 再往里按"用户名目录"清理会误删用户真目录里的同名空目录。
            if (trimmed[1] == ':' && char.IsLetter(trimmed[0]))
            {
                string[] segments = trimmed.Substring(2).Split(separators, StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length < 2 || HasDotSegment(segments))
                {
                    return string.Empty;
                }
                return trimmed.Substring(0, 2) + "\\" + segments[0];
            }

            // UNC：\\server\share\第一级\第二级…，根是 \\server\share\第一级。
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            {
                string[] segments = trimmed.Substring(2).Split(separators, StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length < 4 || HasDotSegment(segments))
                {
                    return string.Empty;
                }
                return @"\\" + segments[0] + @"\" + segments[1] + @"\" + segments[2];
            }

            return string.Empty;
        }

        /// <summary>
        /// 是否含 "." / ".." 段。本方法不做路径归一化，遇到这类写法算不出可靠的根，
        /// 直接返回空串让调用方跳过清理：少做一次收尾，远好过按错误的根去删目录。
        /// </summary>
        private static bool HasDotSegment(string[] segments)
        {
            foreach (string segment in segments)
            {
                if (string.Equals(segment, ".", StringComparison.Ordinal)
                    || string.Equals(segment, "..", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static string ReadRegistryValue(string subKey, string name)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(subKey))
            {
                if (key == null)
                {
                    return string.Empty;
                }
                object value = key.GetValue(name, string.Empty);
                return value == null ? string.Empty : Convert.ToString(value);
            }
        }

        private static void WriteRegistryValue(string subKey, string name, string value, RegistryValueKind kind)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(subKey))
            {
                if (key != null)
                {
                    key.SetValue(name, value, kind);
                }
            }
        }

        private static void DeleteRegistryValue(string subKey, string name)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(subKey, true))
            {
                if (key != null)
                {
                    key.DeleteValue(name, false);
                }
            }
        }
    }
}

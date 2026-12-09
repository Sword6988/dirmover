using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;

namespace UserDM.Wpf.Services
{
    /// <summary>
    /// 系统环境检查：PE 检测、系统版本判定、固定磁盘（排除 USB）枚举、结束 explorer。
    /// </summary>
    public static class SystemService
    {
        private static bool _usbDetectionAvailable = true;

        /// <summary>上一次 USB 枚举是否成功。失败时目标盘列表可能混入移动磁盘，需提示用户确认。</summary>
        public static bool UsbDetectionAvailable
        {
            get { return _usbDetectionAvailable; }
        }

        /// <summary>PE 环境判定：MiniNT 键存在，或 SystemBootDevice 为 ramdisk(0)。</summary>
        public static bool IsPeEnvironment()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey miniNt = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\MiniNT"))
                {
                    if (miniNt != null)
                    {
                        return true;
                    }
                }

                using (Microsoft.Win32.RegistryKey control = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control"))
                {
                    if (control != null)
                    {
                        object boot = control.GetValue("SystemBootDevice", string.Empty);
                        if (string.Equals(Convert.ToString(boot), "ramdisk(0)", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 注册表不可访问时不误判为 PE。
            }
            return false;
        }

        /// <summary>返回 kernel32.dll 版本前 3 字符对应的数值，例如 6.1 / 10.0。</summary>
        public static double GetOsVersion()
        {
            Version version = Environment.OSVersion.Version;
            return version.Major + version.Minor / 10.0;
        }

        /// <summary>是否执行 Win8+ 的 GUID 注册表分支（版本 &gt; 6.1）。</summary>
        public static bool IsAboveWin61()
        {
            return GetOsVersion() > 6.1;
        }

        /// <summary>FIXED 驱动器数量（未经 USB 过滤）。</summary>
        public static int GetFixedDriveCount()
        {
            int count = 0;
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                    {
                        count++;
                    }
                }
                catch (Exception)
                {
                    // 光驱等可能无法查询 IsReady。
                }
            }
            return count;
        }

        /// <summary>
        /// FIXED 且非 USB 的盘符列表（大写字母，无冒号）。
        /// 跳过系统盘（Windows 所在分区的盘符），而不是固定跳过"第一个固定盘"（通常是 C:），
        /// 避免多硬盘或盘符乱序时误跳过非系统盘。
        /// </summary>
        public static List<string> GetFixedNonUsbDriveLetters()
        {
            HashSet<string> usbLetters = GetUsbDriveLetters();
            List<string> result = new List<string>();
            List<DriveInfo> fixedDrives = new List<DriveInfo>();

            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                    {
                        fixedDrives.Add(drive);
                    }
                }
                catch (Exception)
                {
                    // 忽略不可访问的驱动器。
                }
            }

            // 跳过系统盘（而不是"第一个 FIXED 盘"），再排除 USB 设备。
            string windowsRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            string systemLetter = string.IsNullOrEmpty(windowsRoot) ? "C" : windowsRoot.Substring(0, 1).ToUpperInvariant();

            for (int i = 0; i < fixedDrives.Count; i++)
            {
                try
                {
                    string letter = fixedDrives[i].Name.Substring(0, 1).ToUpperInvariant();
                    if (string.Equals(letter, systemLetter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (!usbLetters.Contains(letter))
                    {
                        result.Add(letter);
                    }
                }
                catch (Exception)
                {
                    // 忽略不可访问的驱动器。
                }
            }
            return result;
        }

        /// <summary>通过 WMI 关联 USB 磁盘到逻辑盘符；失败时返回空集合。</summary>
        private static HashSet<string> GetUsbDriveLetters()
        {
            HashSet<string> letters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _usbDetectionAvailable = true;
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "root\\CIMV2", "SELECT DeviceID FROM Win32_DiskDrive WHERE InterfaceType='USB'"))
                {
                    foreach (ManagementObject disk in searcher.Get())
                    {
                        string deviceId = Convert.ToString(disk["DeviceID"], System.Globalization.CultureInfo.InvariantCulture);
                        if (string.IsNullOrEmpty(deviceId))
                        {
                            continue;
                        }
                        string escaped = deviceId.Replace("\\", "\\\\").Replace("'", "\\'");
                        string partitionQuery = "ASSOCIATORS OF {Win32_DiskDrive.DeviceID='" + escaped +
                            "'} WHERE AssocClass=Win32_DiskDriveToDiskPartition";
                        using (ManagementObjectSearcher partitionSearcher = new ManagementObjectSearcher(partitionQuery))
                        {
                            foreach (ManagementObject partition in partitionSearcher.Get())
                            {
                                string partitionId = Convert.ToString(partition["DeviceID"], System.Globalization.CultureInfo.InvariantCulture);
                                if (string.IsNullOrEmpty(partitionId))
                                {
                                    continue;
                                }
                                string escapedPartition = partitionId.Replace("\\", "\\\\").Replace("'", "\\'");
                                string logicalQuery = "ASSOCIATORS OF {Win32_DiskPartition.DeviceID='" + escapedPartition +
                                    "'} WHERE AssocClass=Win32_LogicalDiskToPartition";
                                using (ManagementObjectSearcher logicalSearcher = new ManagementObjectSearcher(logicalQuery))
                                {
                                    foreach (ManagementObject logical in logicalSearcher.Get())
                                    {
                                        string name = Convert.ToString(logical["DeviceID"], System.Globalization.CultureInfo.InvariantCulture);
                                        if (!string.IsNullOrEmpty(name) && name.Length >= 1)
                                        {
                                            letters.Add(name.Substring(0, 1).ToUpperInvariant());
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // WMI 不可用时退化为仅按 DriveType 过滤，并标记检测结果不可信，由 UI 提示用户确认目标盘。
                _usbDetectionAvailable = false;
            }
            return letters;
        }

        /// <summary>结束 explorer.exe；外壳由系统自动重启。</summary>
        public static void KillExplorer()
        {
            try
            {
                Process[] processes = Process.GetProcessesByName("explorer");
                foreach (Process process in processes)
                {
                    try
                    {
                        process.Kill();
                    }
                    catch (Exception)
                    {
                        // 已退出或无权限时忽略。
                    }
                }
            }
            catch (Exception)
            {
                // 枚举失败时忽略。
            }
        }
    }
}

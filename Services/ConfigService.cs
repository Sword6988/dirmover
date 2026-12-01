using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UserDM.Wpf.Models;

namespace UserDM.Wpf.Services
{
    /// <summary>
    /// INI 读写。读写都不依赖 profile API：
    /// 读取自行判定编码（ANSI / UTF-8 带或不带 BOM / UTF-16），
    /// 写入自行落盘并按内容选择 Explorer 认可的编码（实测只认 ANSI 与 UTF-16 LE）。
    /// </summary>
    public static class ConfigService
    {
        /// <summary>INI 文件实际使用的字节编码。</summary>
        private enum IniEncoding
        {
            None = 0,
            Ascii,
            Ansi,
            Utf8Bom,
            Utf8NoBom,
            Utf16Le,
            Utf16Be
        }

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly Encoding Gbk = ResolveGbk();

        private static Encoding ResolveGbk()
        {
            try
            {
                return Encoding.GetEncoding(936);
            }
            catch (Exception)
            {
                // 极端情况下代码页不可用，退化为系统 ANSI，判定精度下降但不影响读写。
                return Encoding.Default;
            }
        }

        /// <summary>配置文件路径：主程序目录下的 UserDM.ini。</summary>
        public static string GetIniPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UserDM.ini");
        }

        /// <summary>读取 INI 值；文件不存在、键不存在或值为空时返回 defaultValue。</summary>
        public static string ReadIni(string path, string section, string key, string defaultValue)
        {
            string value;
            if (TryReadIni(path, section, key, out value) && !string.IsNullOrEmpty(value))
            {
                return value;
            }
            return defaultValue;
        }

        /// <summary>
        /// 按段/键查找配置值。编码判定顺序：BOM（UTF-8 / UTF-16 LE / UTF-16 BE）→
        /// 无 BOM 时严格 UTF-8 与系统 ANSI 双解，取更像正常文本的一侧。
        /// </summary>
        private static bool TryReadIni(string path, string section, string key, out string value)
        {
            value = null;
            string[] lines;
            try
            {
                if (!File.Exists(path))
                {
                    return false;
                }
                lines = ReadAllLinesDetectEncoding(path);
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }

            string currentSection = null;
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                {
                    continue;
                }
                if (line[0] == '[')
                {
                    int end = line.IndexOf(']');
                    currentSection = end > 1 ? line.Substring(1, end - 1).Trim() : null;
                    continue;
                }
                if (!string.Equals(currentSection, section, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                int separator = line.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }
                string name = line.Substring(0, separator).Trim();
                if (!string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                value = Unquote(line.Substring(separator + 1).Trim());
                return true;
            }
            return false;
        }

        /// <summary>按 BOM 判定编码并把文件切成行；无 BOM 时用启发式区分 UTF-8 与 ANSI。</summary>
        private static string[] ReadAllLinesDetectEncoding(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            IniEncoding encoding;
            string text = Decode(bytes, out encoding);
            return SplitLines(text);
        }

        private static string[] SplitLines(string text)
        {
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        }

        /// <summary>把字节还原成文本，并给出判定出的编码。</summary>
        private static string Decode(byte[] bytes, out IniEncoding encoding)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encoding = IniEncoding.Utf8Bom;
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = IniEncoding.Utf16Le;
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encoding = IniEncoding.Utf16Be;
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            }

            // 无 BOM：严格 UTF-8 解码失败说明只能是 ANSI。
            string utf8Text;
            try
            {
                utf8Text = StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                encoding = IniEncoding.Ansi;
                return Encoding.Default.GetString(bytes);
            }

            if (IsAsciiOnly(utf8Text))
            {
                encoding = IniEncoding.Ascii;
                return utf8Text;
            }

            // 代理对（emoji、扩展区汉字）不可能是 GBK 解码产物，属硬判据。
            if (HasSupplementaryChar(utf8Text))
            {
                encoding = IniEncoding.Utf8NoBom;
                return utf8Text;
            }

            // 歧义区：GBK 的双字节序列可能恰好是合法 UTF-8（例如“目录”的 C4BF C2BC），
            // 单看解码是否成功会误判，改为比较两侧“像正常文本”的字符数。
            string ansiText = Encoding.Default.GetString(bytes);
            int utf8Score = ScoreCommonText(utf8Text);
            int ansiScore = ScoreCommonText(ansiText);

            if (ansiScore > utf8Score)
            {
                encoding = IniEncoding.Ansi;
                return ansiText;
            }
            if (utf8Score > ansiScore)
            {
                encoding = IniEncoding.Utf8NoBom;
                return utf8Text;
            }
            // 得分相同：沿用 ANSI，与旧版读取行为一致。
            encoding = IniEncoding.Ansi;
            return ansiText;
        }

        private static bool IsAsciiOnly(string text)
        {
            foreach (char c in text)
            {
                if (c > 0x7F)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>是否包含代理对字符（emoji、扩展区汉字）。</summary>
        private static bool HasSupplementaryChar(string text)
        {
            foreach (char c in text)
            {
                if (char.IsSurrogate(c))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 该文本能否用系统 ANSI 代码页完整表示（emoji、代理对、扩展区汉字不能）。
        /// 判定必须用 <see cref="Encoding.Default"/>（即落盘时真正用的那套 ANSI 代码页），
        /// 不能用固定 GBK(936)：在非中文系统上两者并不相同——GBK 认为"文"是双字节可表示，
        /// 而 CP1252 编码出来只有一个 '?'，于是中文名会被写成问号。判定与落盘保持同一套编码即可。
        /// </summary>
        private static bool IsAnsiRepresentable(string text)
        {
            foreach (char c in text)
            {
                if (c < 0x80)
                {
                    continue;
                }
                if (char.IsSurrogate(c))
                {
                    return false;
                }
                if (Encoding.Default.GetByteCount(new string(c, 1)) < 2)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 统计“像正常中文文本”的字符数：GB2312 一级常用汉字、中日韩标点、全角字符、假名各计 1 分。
        /// 用于 ANSI 与 UTF-8 都能解码成功时消歧——被错解的字节通常落成生僻字或西文符号。
        /// </summary>
        private static int ScoreCommonText(string text)
        {
            int score = 0;
            foreach (char c in text)
            {
                if (c < 0x80)
                {
                    continue;
                }
                if (c >= 0x3000 && c <= 0x303F)
                {
                    score++;
                    continue;
                }
                if (c >= 0xFF00 && c <= 0xFFEF)
                {
                    score++;
                    continue;
                }
                if (c >= 0x3040 && c <= 0x30FF)
                {
                    score++;
                    continue;
                }
                if (IsLevel1Hanzi(c))
                {
                    score++;
                }
            }
            return score;
        }

        /// <summary>是否 GB2312 一级常用汉字（B0A1–D7F9）。</summary>
        private static bool IsLevel1Hanzi(char c)
        {
            if (c < 0x4E00 || c > 0x9FFF)
            {
                return false;
            }
            byte[] bytes = Gbk.GetBytes(new string(c, 1));
            if (bytes.Length != 2)
            {
                return false;
            }
            int code = (bytes[0] << 8) | bytes[1];
            return code >= 0xB0A1 && code <= 0xD7F9;
        }

        /// <summary>去掉值两侧成对的引号（与 profile API 的行为一致）。</summary>
        private static string Unquote(string value)
        {
            if (value.Length >= 2)
            {
                char first = value[0];
                if ((first == '"' || first == '\'') && value[value.Length - 1] == first)
                {
                    return value.Substring(1, value.Length - 2);
                }
            }
            return value;
        }

        /// <summary>写入单个 INI 值。</summary>
        public static void WriteIni(string path, string section, string key, string value)
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            values[key] = value ?? string.Empty;
            WriteIniValues(path, section, values);
        }

        /// <summary>一次写入同一段的多个键：读一次、写一次，不留中间状态。</summary>
        public static void WriteIniValues(string path, string section, IDictionary<string, string> values)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("INI 路径不能为空。", "path");
            }
            if (values == null || values.Count == 0)
            {
                return;
            }

            IniEncoding original = IniEncoding.None;
            string text = string.Empty;
            if (File.Exists(path))
            {
                text = Decode(File.ReadAllBytes(path), out original);
            }

            List<string> lines = new List<string>(SplitLines(text));
            // 行切分会在末尾留下一个空元素，写回时去掉，避免文件每次增长。
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            foreach (KeyValuePair<string, string> pair in values)
            {
                SetValue(lines, section, pair.Key, pair.Value);
            }
            // 旧版用 profile API 在 UTF-8 BOM 文件上写入时会追加出第二个同名段，
            // Explorer 只读第一个段，重复段属于损坏残留：把其中独有的键并进第一个段后清掉。
            MergeDuplicateSections(lines, section);

            string updated = string.Join("\r\n", lines.ToArray()) + "\r\n";
            WriteAllTextAtomic(path, updated, ChooseWriteEncoding(updated, original));
        }

        /// <summary>在行集合中就地修改或追加一个键值。</summary>
        private static void SetValue(List<string> lines, string section, string key, string value)
        {
            // 值里的换行会破坏 INI 结构，直接去掉。
            value = (value ?? string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);
            string newLine = key + "=" + value;

            int sectionStart = FindSectionStart(lines, section);
            if (sectionStart < 0)
            {
                if (lines.Count > 0 && lines[lines.Count - 1].Trim().Length > 0)
                {
                    lines.Add(string.Empty);
                }
                lines.Add("[" + section + "]");
                lines.Add(newLine);
                return;
            }

            int sectionEnd = FindSectionEnd(lines, sectionStart);
            for (int i = sectionStart + 1; i < sectionEnd; i++)
            {
                string name = GetKeyName(lines[i]);
                if (name != null && string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = newLine;
                    return;
                }
            }

            // 键不存在：追加到该段最后一个有效行之后。
            lines.Insert(FindSectionLastContentLine(lines, sectionStart) + 1, newLine);
        }

        /// <summary>解析段头行，返回段名；不是段头时返回 null。</summary>
        private static string GetSectionName(string line)
        {
            string text = line.Trim();
            if (text.Length < 3 || text[0] != '[')
            {
                return null;
            }
            int end = text.IndexOf(']');
            return end > 1 ? text.Substring(1, end - 1).Trim() : null;
        }

        /// <summary>解析键值行的键名；空行、注释、非键值行返回 null。</summary>
        private static string GetKeyName(string line)
        {
            string text = line.Trim();
            if (text.Length == 0 || text[0] == ';' || text[0] == '#')
            {
                return null;
            }
            int separator = text.IndexOf('=');
            return separator > 0 ? text.Substring(0, separator).Trim() : null;
        }

        /// <summary>找到指定段的段头下标；没有该段时返回 -1。</summary>
        private static int FindSectionStart(List<string> lines, string section)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                string name = GetSectionName(lines[i]);
                if (name != null && string.Equals(name, section, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>返回段的作用范围终点（不含）：下一个段头的下标，或行数。</summary>
        private static int FindSectionEnd(List<string> lines, int sectionIndex)
        {
            for (int i = sectionIndex + 1; i < lines.Count; i++)
            {
                if (GetSectionName(lines[i]) != null)
                {
                    return i;
                }
            }
            return lines.Count;
        }

        /// <summary>段内最后一行有效内容的下标；空段返回段头下标。</summary>
        private static int FindSectionLastContentLine(List<string> lines, int sectionIndex)
        {
            int end = FindSectionEnd(lines, sectionIndex);
            int last = sectionIndex;
            for (int i = sectionIndex + 1; i < end; i++)
            {
                string line = lines[i].Trim();
                if (line.Length > 0 && line[0] != ';' && line[0] != '#')
                {
                    last = i;
                }
            }
            return last;
        }

        /// <summary>
        /// 把同名的重复段并进第一个段（Explorer 只读第一个段）。重复段是旧版用 profile API
        /// 往 UTF-8 BOM 文件里追加时留下的损坏残留。
        /// 合并规则：第一个段里没有的键搬进去，已有键以第一个段为准（与读取语义一致）；
        /// 重复段里的注释随段一起丢弃——它们描述的是不再存在的那个段。
        /// </summary>
        private static void MergeDuplicateSections(List<string> lines, string section)
        {
            int firstIndex = FindSectionStart(lines, section);
            if (firstIndex < 0)
            {
                return;
            }
            int firstEnd = FindSectionEnd(lines, firstIndex);

            List<int> duplicates = new List<int>();
            for (int i = firstEnd; i < lines.Count; i++)
            {
                string name = GetSectionName(lines[i]);
                if (name != null && string.Equals(name, section, StringComparison.OrdinalIgnoreCase))
                {
                    duplicates.Add(i);
                }
            }
            if (duplicates.Count == 0)
            {
                return;
            }

            HashSet<string> knownKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = firstIndex + 1; i < firstEnd; i++)
            {
                string key = GetKeyName(lines[i]);
                if (key != null)
                {
                    knownKeys.Add(key);
                }
            }

            List<string> moved = new List<string>();
            foreach (int start in duplicates)
            {
                int end = FindSectionEnd(lines, start);
                for (int i = start + 1; i < end; i++)
                {
                    string key = GetKeyName(lines[i]);
                    if (key == null || !knownKeys.Add(key))
                    {
                        continue;
                    }
                    moved.Add(lines[i].Trim());
                }
            }

            // 从后往前删，避免前面的下标失效；段前的空行一并删除，不留连续空行。
            for (int n = duplicates.Count - 1; n >= 0; n--)
            {
                int start = duplicates[n];
                int end = FindSectionEnd(lines, start);
                while (start > firstEnd && lines[start - 1].Trim().Length == 0)
                {
                    start--;
                }
                lines.RemoveRange(start, end - start);
            }

            if (moved.Count > 0)
            {
                lines.InsertRange(FindSectionLastContentLine(lines, firstIndex) + 1, moved);
            }
        }

        /// <summary>
        /// 选择落盘编码。Desktop.ini 由 Explorer 直接解析，实测只认 ANSI 与 UTF-16 LE：
        /// UTF-8（带或不带 BOM）不生效，UTF-16 BE 会读成乱码。
        /// 因此原有内容为 UTF-16 时保持 UTF-16 LE；含 ANSI 无法表示的字符时升级为 UTF-16 LE；
        /// 其余情况写 ANSI，兼容性最好。
        /// </summary>
        private static IniEncoding ChooseWriteEncoding(string text, IniEncoding original)
        {
            if (original == IniEncoding.Utf16Le || original == IniEncoding.Utf16Be)
            {
                return IniEncoding.Utf16Le;
            }
            return IsAnsiRepresentable(text) ? IniEncoding.Ansi : IniEncoding.Utf16Le;
        }

        private static byte[] Encode(string text, IniEncoding encoding)
        {
            if (encoding != IniEncoding.Utf16Le)
            {
                return Encoding.Default.GetBytes(text);
            }
            byte[] body = Encoding.Unicode.GetBytes(text);
            byte[] withBom = new byte[body.Length + 2];
            withBom[0] = 0xFF;
            withBom[1] = 0xFE;
            Buffer.BlockCopy(body, 0, withBom, 2, body.Length);
            return withBom;
        }

        /// <summary>
        /// 先写临时文件再替换，避免写入中途失败留下半截 Desktop.ini。
        /// 目标文件的属性（隐藏/系统）由调用方在写完后重设，替换时只清理只读位。
        /// </summary>
        private static void WriteAllTextAtomic(string path, string text, IniEncoding encoding)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temp, Encode(text, encoding));

            try
            {
                if (!File.Exists(path))
                {
                    File.Move(temp, path);
                    return;
                }

                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                }

                try
                {
                    File.Replace(temp, path, null);
                }
                catch (IOException)
                {
                    File.Copy(temp, path, true);
                    File.Delete(temp);
                }
                catch (PlatformNotSupportedException)
                {
                    // FAT32/exFAT 等非 NTFS 卷不支持 File.Replace，退化为直接覆盖。
                    File.Copy(temp, path, true);
                    File.Delete(temp);
                }
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try
                    {
                        File.Delete(temp);
                    }
                    catch (IOException)
                    {
                        // 临时文件清理失败不影响结果，下次写入会覆盖同名之外的临时文件。
                    }
                }
            }
        }

        /// <summary>
        /// 判断已存在的 Desktop.ini 是否用了 Explorer 能识别的编码（ANSI / UTF-16 LE）。
        /// UTF-8（含带 BOM）与 UTF-16 BE 都不会被采纳，需要按新编码重写。
        /// </summary>
        public static bool IsDesktopIniEncodingSupported(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return true;
                }
                IniEncoding encoding;
                Decode(File.ReadAllBytes(path), out encoding);
                return encoding == IniEncoding.Ascii
                    || encoding == IniEncoding.Ansi
                    || encoding == IniEncoding.Utf16Le;
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }

        /// <summary>去掉换行/NUL 并限制长度，避免配置值破坏 INI 结构与窗口标题排版。</summary>
        public static string SanitizeSingleLine(string value, int maxLength, string fallback)
        {
            if (string.IsNullOrEmpty(value))
            {
                return fallback;
            }
            value = value.Replace("\r", string.Empty).Replace("\n", string.Empty).Replace("\0", string.Empty).Trim();
            if (value.Length == 0)
            {
                return fallback;
            }
            return value.Length > maxLength ? value.Substring(0, maxLength) : value;
        }

        /// <summary>
        /// 读取 INI 配置。配置文件不存在时使用内置默认值。
        /// </summary>
        public static AppSettings Load()
        {
            AppSettings settings = new AppSettings();
            settings.IniPath = GetIniPath();
            settings.HasIni = File.Exists(settings.IniPath);

            settings.Title = SanitizeSingleLine(
                ReadIni(settings.IniPath, "config", "Title", Strings.AppTitleDefault), 80, Strings.AppTitleDefault);
            settings.CnDiy = SanitizeSingleLine(
                ReadIni(settings.IniPath, "config", "CnDiy", "用户目录"), 60, "用户目录");

            string noDrive = ReadIni(settings.IniPath, "config", "NoDrive", "other");
            settings.NoDriveKeep = string.Equals(noDrive, "keep", StringComparison.OrdinalIgnoreCase);

            settings.Option = ReadIni(settings.IniPath, "config", "Option", "0|1|2|3|4|5|6");
            settings.Destination = ReadIni(settings.IniPath, "config", "Destination", "?");
            settings.UserDir = string.Equals(ReadIni(settings.IniPath, "config", "UserDir", "1"), "1", StringComparison.Ordinal);

            return settings;
        }
    }
}

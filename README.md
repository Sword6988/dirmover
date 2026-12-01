# UserDM.Wpf

`UserDM.exe`（用户资料转移工具 v2.22.10.1，AutoIt 原程序）的 C# / WPF 重写版。  
目标框架 .NET Framework 4.8，零第三方 NuGet，仅使用 BCL、WPF 与 `System.Management`。

## 项目结构

```
.
├── UserDM.Wpf.csproj        # 老式 csproj，ApplicationManifest + WPF Resource，无 .exe.config
├── app.manifest             # requireAdministrator + PerMonitorV2 DPI 感知
├── App.xaml / App.xaml.cs   # 单实例、PE 环境、系统版本检查、Win11 风格全局样式资源（含矢量图标与自绘 ComboBox 模板）
├── MainWindow.xaml(.cs)     # 840x640 单页界面（资料转移）与全部交互（页头+卡片分区布局）
├── Controls/DialogWindow.xaml(.cs)  # 与主界面风格一致的自绘弹窗（替代系统 MessageBox）
├── Models/AppModels.cs      # DirectoryItem / AppSettings / 原版文案常量 / 7 项目录定义（按用户要求移除 Cookies/网页缓存/历史/最近文档/临时目录）
├── Services/ConfigService.cs    # INI 读写（自研编码判定）与 Desktop.ini 写入
├── Services/SystemService.cs    # PE 检测、系统版本、WMI、FIXED 非 USB 盘枚举
├── Services/TransferService.cs  # 转移 / 恢复 / 注册表 / Desktop.ini / 清理
├── tips.ico                 # 重绘版图标（Win11 蓝色文件夹+白色徽章转移箭头，16~256px 多尺寸），编译为 WPF Resource + Win32 图标
├── make_icon.ps1            # 重新生成 tips.ico 的 GDI+ 绘图脚本
├── capture_redesign.ps1     # UIA 自动化截图脚本（主窗口/警告弹窗/确认弹窗）
├── build.ps1                # Release 编译、复制单 exe、输出 SHA256
└── README.md
```

## 编译

在 Windows 上以管理员或普通用户身份打开 PowerShell：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

脚本优先通过 `vswhere` 定位 Visual Studio 的 MSBuild，其次使用  
`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe`。  
输出为 `bin\Release\UserDM.exe`，并复制到 `dist\UserDM.exe`，同时打印 SHA256。  
`tips.ico` 已作为资源编译进 exe，运行时不依赖图标文件；项目关闭绑定重定向生成，不产生 `.exe.config`。

运行需要系统已安装 .NET Framework 4.8（Windows 10/11 自带）。

## 配置文件

主程序目录下 `UserDM.ini`：

```ini
[config]
Option=0|1|2|3|4|5|6
Destination=auto
UserDir=1
NoDrive=other
Title=用户资料转移工具
CnDiy=用户目录
```

|   |   |
| - | - |

- `Option`：默认勾选的项目索引（0~6），以 `|` 连接。
- `Destination`：`auto`/空表示使用推荐路径；合法值为 `X:\一级目录`；`?` 表示无配置文件的默认状态。
- `NoDrive`：`other` 表示配置路径无效时改用推荐路径；`keep` 表示保持系统默认不变。

按用户要求已移除"配置文件"与"使用说明"页签，界面仅保留"资料转移"页。上述字段仍由程序**读取生效**，但不再提供界面保存入口；如需修改请手动编辑 `UserDM.ini`。旧版配置文件里已废弃的若干键会被直接忽略，不影响其余配置生效。

文件编码：`UserDM.ini` 支持 ANSI(GBK)、UTF-8（带或不带 BOM）、UTF-16 LE/BE（带 BOM）。判定顺序为 BOM 优先；无 BOM 时同时按严格 UTF-8 与系统 ANSI 解码，比较两侧“像正常文本”的字符数（GB2312 一级常用汉字、中日韩标点、全角字符、假名），取更可信的一侧。只按“UTF-8 能否解码成功”判定会误伤 GBK——例如“目录”的 GBK 字节 `C4 BF C2 BC` 恰好是合法 UTF-8，会被读成 `Ŀ¼`。含代理对（emoji、扩展区汉字）时直接判为 UTF-8，因为 GBK 不可能产生代理对。相关脚本：`analysis_output/test_ini_encoding.ps1`。

## 与原程序的差异

- 按用户要求做了界面精简：移除"使用说明"/"配置文件"页签，仅保留"资料转移"页；目录列表由 12 项减为 7 项（移除 Cookies/网页缓存/历史记录/最近文档/临时目录）；移除"推荐选择"按钮（与全选功能重复）、"退出程序"按钮（与窗口关闭按钮重复）、窗口底部状态栏（欢迎使用/系统版本/品牌标识）与页面内的绿色状态提示条。
- UI 重设计（2026-11）：移除只剩单页的多余 TabBar，改为「页头图标标题区 + 选择目录卡片（含全选）+ 转移设置卡片 + 底部操作栏」四区布局；下拉框换为自绘 Win11 模板（圆角输入框、阴影下拉层、可编辑内嵌文本框）。
- 全部弹窗统一为自绘 DialogWindow：圆角白卡片 + 阴影、程序图标标题栏、语义图标徽章（信息/问号/警告/错误四色）、Win11 主/次按钮，支持 Esc 取消、Enter 确认、拖动标题栏移动；主窗口 2 处确认框与 App 启动 4 处提示框均已替换系统 MessageBox。按钮文案统一为纯中文（确定 / 是 / 否），去掉原程序遗留的 `(&S)` 式访问键标记——WPF 只识别下划线写法，这类标记会原样显示在按钮上。
- 状态提示条隐藏后，`StatusLabel` 控件仍保留（Collapsed）供后台状态更新与错误提示逻辑使用，这些功能照常运行但界面不再显示文字。
- 失败弹窗（新增）：因状态条隐藏、失败时界面无可见反馈，`DoTransfer` / `DoRestore` 的失败分支（目标路径非法、`LastError`、未捕获异常）会弹出统一风格的错误弹窗，使用 `DialogIcon.Error` 红色徽章并居中于主窗口。相关脚本：`capture_faildialog.ps1`（截图）、`measure_dialog.ps1`（量居中偏差）、`verify_noauto.ps1`（验证自动执行/自动退出已移除且失败弹窗仍在）。
- 自动执行/自动退出功能已按用户要求**整体移除**：相关配置项与触发逻辑一并删除，所有操作都必须由用户点击触发。原先"看不见的定时器会自己动文件/自己关窗口"的风险随之消除，任何失败都会通过弹窗可见地提示。
- 界面使用 WPF 呈现，字体改为 Segoe UI Variable / Segoe UI，按钮与分组框采用圆角和 Win11 系统色，布局坐标、控件种类、文案与操作行为严格对齐原程序。
- 程序图标（标题栏/任务栏/exe 图标）已重绘为主题化设计：Win11 蓝色渐变文件夹 + 白色圆形徽章内蓝色右向转移箭头，16~256px 共 7 个尺寸，可运行 `make_icon.ps1` 重新生成。
- 未使用 `imageres.dll` / `ieframe.dll` 的 ListView 项图标（WPF 原生控件不直接支持该索引方式），其余功能不受影响。
- 完成提示（新增）：转移/恢复结束后用信息弹窗告知结果（"操作全部完成！""未勾选或路径相同！""操作成功，勾选的项目已全部恢复到系统默认值了"），与失败弹窗对称，避免点完按钮界面毫无变化。相关脚本：`analysis_output/test_noop_transfer.ps1`。
- 复制在后台线程执行（`Task.Run` + Dispatcher 回调）：界面不再"未响应"；处理期间显示居中遮罩卡片（不确定进度条 + 当前项目文案），并禁止关闭窗口，避免复制被中断在中间态。工作线程只静默改数据（`SetCurrentPathQuiet`），操作结束后在 UI 线程统一刷新列表——在非 UI 线程发 `PropertyChanged` 会让 WPF 绑定永久失效。相关脚本：`analysis_output/test_crossthread_binding.ps1`。
- 置顶策略按"有无主窗口"区分：带 Owner 的弹窗居中于主窗口、不置顶；启动期 4 处提示框（初始化失败 / 重复运行 / PE 环境 / 系统过旧）显示时主窗口尚未创建，实测仅靠 `Activate()` 抢不到前台，会被其它程序窗口完全盖住（弹窗中心点命中的是别的进程），用户以为程序没反应，因此这 4 处改为置顶显示。相关脚本：`analysis_output/test_startup_topmost.ps1`。
- 自定义标题统一生效：INI 的 `Title` 同时作用于窗口标题栏、页头标题与全部弹窗标题（页头原先写死默认文案，会出现"标题栏新名字、页头旧名字"）。相关脚本：`analysis_output/test_custom_title.ps1`。
- INI 读写都不再依赖 profile API。读取按 BOM/内容判定编码；写 `Desktop.ini` 时自行落盘，并按内容选择 Explorer 真正认的编码——实测（`analysis_output/probe_desktopini_shell.ps1`）Explorer 只认 ANSI 与 UTF-16 LE，UTF-8（带不带 BOM）完全不生效，UTF-16 BE 会被读成乱码。因此纯 GBK 可表示的内容写 ANSI，含 emoji / 扩展区汉字时写 UTF-16 LE（`probe_desktopini_u16.ps1` 实测 Explorer 能正确显示）。写入流程为“读原文件 → 就地改键 → 同目录临时文件替换”，保留注释、其他段与键顺序，重复写入字节不变；旧版用 profile API 往 UTF-8 BOM 文件里追加出的重复段会在重写时**合并**——第一个段没有的键搬进第一个段，已有键以第一个段为准，重复段内的注释随该段丢弃，不会整体丢键。相关脚本：`analysis_output/test_desktopini_encoding.ps1`、`test_desktopini_structure.ps1`、`test_desktopini_explorer.ps1`。
- 自定义目录名生效需要两层条件：`Desktop.ini` 的 `LocalizedResourceName` 正确，且目标目录本身带 System 或 ReadOnly 属性（实测：无特殊属性的目录显示真实目录名，补上 System 后立即生效）。因此写完后会复核目录属性，缺属性时追加“目标目录缺少系统/只读属性，自定义名称可能不显示”；属性设置与收尾清理分开告警，属性设置失败不会连带跳过清理。相关脚本：`analysis_output/test_desktopini_attrwarn.ps1`。
- 已知文件夹（文档 / 收藏夹 / 图片 / 音乐 / 视频 / 下载 / 桌面）转移或恢复后，目录名不再依赖系统的 shell32 资源 ID。原因：这些目录在**标准位置**时名字由 Windows 内部名称表给出，与 `desktop.ini` 无关——实测 `C:\Users\Default\Favorites` 只有 ReadOnly 属性且**根本没有 `desktop.ini`**，却照样显示“收藏夹”；一旦搬到 `D:\UserData\...`，名字改由目录里那份 `desktop.ini` 决定，而系统自带那份用的是资源引用（`@%SystemRoot%\system32\shell32.dll,-21796`），在新版 Windows 上可能不再返回中文。实测 Windows 11 build 26300：同一目录下桌面、文档、下载、音乐、图片、视频都显示中文，**只有 `Favorites` 显示成英文**（`-21796` 已退化）。因此新增 `WriteFolderDisplayName`：写完注册表、设好 System 属性之后，按注册表值名映射到系统标准中文名（桌面 / 文档 / 收藏夹 / 图片 / 音乐 / 视频 / 下载）写一份**直接名字**的 `Desktop.ini`——只改 `LocalizedResourceName` 一个键，`IconResource` 等原有内容与键顺序都保留；只在现有值是 `@` 开头的资源引用或为空时才写，用户自己设过的直接名字一律保留；Transfer 与 Restore 两个方向都做。认不出的值名跳过，不做猜测性改名。注意这里用的是系统标准名而不是界面文案（`DirectoryItem.Name` 是“我的文档”“下载目录”，与资源管理器显示的“文档”“下载”不同）。
- 源目录不存在（被手动删除或所在盘符不可用）时不再"只写注册表就报完成"：跳过该项，并在完成弹窗中以"提示：源目录不存在，已跳过：…"告知，注册表与目标目录都保持原状。相关脚本：`analysis_output/test_missing_source.ps1`。
- 恢复收尾按"本次涉及的每个目标根"清理用户名空壳目录：多个项目分散在 D:\UserData、E:\UserData 时不再只清最后一个根。相关脚本：`analysis_output/test_restore_roots.ps1`。
- 收尾清理链（`ExtractRoot` → `CleanupMovedRoots` → `CleanupUserFolder`）的"根"必须能安全反推：盘符路径取 `X:\第一级目录`，UNC 取 `\\server\share\第一级目录`，其它一律不给清理起点。（1）旧 `ExtractRoot` 按 `IndexOf('\\', 3)` 切片，`D:\` 会抛 `ArgumentOutOfRangeException`，`\\server\share\x` 会切成 `\\server`——把主机名当成根，清理阶段就会去删 `\\server\用户名`，共享被整棵删掉；`\\?\D:\x` 则切成 `\\?`。现改为先还原 `\\?\`/`\\?\UNC\` 前缀，再按分隔符切段：盘符需两级以上、UNC 需四级以上才推导根，含 `.`/`..` 段直接放弃（不归一化，宁可少清一次也不按错误的根删目录）。（2）`CleanupUserFolder` 增加删除起点校验：只接受本地 `X:\第一级目录`，盘符根（`D:\` 曾能删掉 `D:\用户名`）、UNC、设备路径一律不清理。相关脚本：`analysis_output/test_root_chain.ps1`。
- 空操作不落盘：勾选项与目标路径完全相同（`changed == false`）时不再创建目标目录、不再写 `Desktop.ini`。相关脚本：`analysis_output/test_desktopini.ps1`。
- 清理零引用代码：20 个已删页签残留的文案常量、WMI 系统描述方法 `GetOsCaption`、9 个无引用样式与画刷（`GhostButtonStyle`、`Win11TextBoxStyle`、`CardGroupBoxStyle`、`InfoBackgroundBrush` 等）。
- 状态栏错误文案（"操作失败：…"）为本重写版为异常兜底新增，原脚本未定义对应文案。
- 复制语义对齐系统资源管理器：保留文件与目录的创建/修改时间、隐藏/系统/只读属性；目标同名文件为只读时先清除只读位再覆盖（重试可成功）；删除源目录前递归清除只读位，避免只读文件导致删除失败。相关脚本：`analysis_output/test_copy_meta.ps1`。
- 重解析点（junction / 符号链接）不再让整次转移失败：`CopyDirectoryRecursive` 遇到**目录级**重解析点由"抛异常中止"改为"跳过并记录"，其余内容照常复制，一次操作里被跳过的链接在全部项目处理完后聚合成**一条**告警（最多列 5 条、单条最多 60 字符，超出部分以"等 N 个"收尾），形如 `已跳过 3 个重解析点目录（junction/符号链接），其内容未复制：Documents\My Music、Documents\My Pictures、Documents\My Videos`。原来的"中止"本意是防递归环与重复复制，但代价是任何用户转移"文档"都必然失败——Windows 给每个用户默认创建 `My Music` / `My Pictures` / `My Videos` 三个指向 `Music` / `Pictures` / `Videos` 的符号链接（不是脏数据）。**文件级**重解析点则刻意保持"复制目标内容"的原行为：OneDrive 等云盘占位文件本身也是重解析点，跳过等于不复制用户的真实文件，而随后源目录会被删除；文件链接也不会构成目录环，复制内容是安全的（副本末尾统一清掉 ReparsePoint 位，落成普通文件）。唯一的例外是文件级链接**复制失败**（例如悬空链接）时降级为"跳过 + 告警"，普通文件复制失败仍旧照原样中止。相关脚本：`analysis_output/test_reparse.ps1`。
- 源目录**本身**就是重解析点时同样跳过并告警（`已跳过重解析点源目录（junction/符号链接）：…`），与盘符根/共享根守卫同级，Transfer 与 Restore 两个方向都有。"转移一个链接"没有合法语义：复制会跟进去，删除会删掉链接指向的真实数据，两头都不可控。
- 删除源目录前先摘除树内的重解析点（新增 `DeleteTreeSafely` = `RemoveReparsePointsRecursive` + `Directory.Delete(path, true)`）。实测结论（.NET Framework 4.8 / CLR 4.0.30319.42000，Windows 10.0.26300，脚本 `analysis_output/probe_delete_reparse_framework.ps1`、`probe_delete_reparse_files.ps1`）：`Directory.Delete(path, true)` **不会跟随**目录符号链接——删的是链接本身，链接目标里的哨兵文件与子目录全部完好；文件级符号链接同样按链接删除。但它遇到 **junction**（`IO_REPARSE_TAG_MOUNT_POINT`）会抛 `IOException`（HRESULT `0x80070057` = `ERROR_INVALID_PARAMETER`）并留下半删的源树，而此时复制与注册表都已生效，用户却收到"操作失败"。因此改为先按"只删链接本身（`Directory.Delete(link, false)` / `File.Delete`，不递归）"摘除树内全部重解析点，再做普通整树删除：既不跟随链接，也不会因为 junction 失败。只读的链接无法直接删除，会先清掉链接自身的只读位——属性是每个链接各自一份，实测改链接不会影响目标。个别链接摘不掉（被占用 / 无权限）时**只告警、不抛异常**（`已跳过无法删除的重解析点（被占用或无权限），源目录未删除干净，请手动清理：…`）：此时复制与注册表都已生效，再报"操作失败"只会让用户误以为整个转移失败。`ClearReadOnlyRecursive` 原有的重解析点 `continue` 保留不动（实测链接目标里的只读文件在删除源树后仍是只读），链接本体由上面的"先摘链接"收尾。
- 删除源目录前清除只读位必须覆盖**目录自身**，不只是子项：`ClearReadOnlyRecursive` 原先只遍历 `GetFiles` / `GetDirectories` 拿到的子项，`path` 自己的 `ReadOnly` 位从来没有被清过。而 Windows 默认就把"收藏夹"建成只读目录（`desktop.ini` 的自定义图标需要），.NET Framework 4.8 的 `Directory.Delete(path, true)` 遇到**只读目录本身**会抛 `IOException 0x80131620`（"对路径…的访问被拒绝。"，.NET Core 2.1+ 才自动清只读位）——于是"转移收藏夹"必然报"操作失败：对路径…的访问被拒绝。"，而此时复制与注册表都已生效，属于**误报失败**（数据没有丢，只是源目录没删掉）。现改为：`ClearReadOnlyRecursive` 在遍历结束后清 `path` 自身（递归调用时子目录各自执行，整棵树含根都被覆盖），`DeleteTreeSafely` 入口再兜底清一次根（只清根、幂等，防止以后有人新增调用方时漏掉这一步），`CleanupUserFolder` 的收尾删除前也先清一次，避免属性回填出的只读目录让收尾清理白做并多出一条噪音告警。Restore 方向同属这条链路，一并覆盖。
- 全选框与单项勾选双向联动：手动勾满 7 项时全选框自动打勾，取消任意一项即自动取消。相关脚本：`analysis_output/test_selectall_sync.ps1`。
- 程序位于桌面的判定按目录边界比较（`D:\Desktop2` 不再被误判为桌面）。
- "清理根目录下用户名子目录"采取保守实现：仅当该目录内没有子目录、且文件数为 0 或仅有 `Desktop.ini` 时才删除，并跳过系统盘，避免误删已转移的资料或用户配置文件。
- 删除源目录的安全守卫：源路径完全来自注册表，属于外部数据。除原有的"盘符根、Windows/System/Program Files/ProgramData/用户目录本身及其上级"外，新增拒绝这些系统目录**内部**的任何路径（含 `AppData` 整棵子树）——这类位置不存在合法的个人文档目录。被守卫拦下时不删除源目录，并通过完成弹窗的"提示："告知用户。相关脚本：`analysis_output/test_safe_delete.ps1`。
- 转移与恢复两个方向都拒绝"源路径是盘符根或共享根"：源路径完全来自注册表，被外部工具改写成 `D:\` 或 `\\server\share` 时，`IsSameOrUnder` 只在目标同盘时生效，目标在另一盘会直接放行，等于把整盘（或整个共享）复制进目标目录——删除那一步虽被安全守卫拦下，副本已经落盘。判定 `IsVolumeOrShareRoot` 统一归一化后比较"路径是否等于自己的根"，覆盖盘符根（`D:\`、`D:`、`D:/`）、共享根（`\\server\share`）、`..`/`.` 归一化写法（`\\server\share\sub\..`）、`\\?\` 长路径前缀（含 `\\?\UNC\` 与 `\\?\D:\sub\..`）、设备名（`\\?\Volume{…}`、`\\?\GLOBALROOT\…`）、多余前导分隔符（`\\\\server\\share`），以及相对路径（`.`、`..`、未展开的 `%VAR%\…`，归一化后会变成程序工作目录）。命中时只跳过该项并以"已跳过路径异常的源目录：…"告警，不影响其它项目。相关脚本：`analysis_output/test_restore_rootguard.ps1`。
- 多条非致命警告按顺序累加后一并显示（`AppendWarning`），不再互相覆盖。相关脚本：`analysis_output/test_warning_accum.ps1`。
- 原程序为 UPX 加壳 AutoIt 脚本；本版本为原生 .NET IL 程序，不属于单文件 Native 打包，运行时依赖系统 .NET Framework 4.8。

## 已知限制

- 转移/恢复涉及注册表 Shell Folders 与目录移动，必须以管理员权限运行（manifest 已声明）。
- USB 磁盘识别依赖 WMI（Win32_DiskDrive 与分区关联）；WMI 不可用时退化为仅按 `DriveType.Fixed` 过滤。
- 目录被占用、权限不足或路径无效时不会崩溃，会弹出错误弹窗说明原因，但该次操作可能部分完成（已完成的目录不会回退）。
- 目标路径仅支持一级英文/数字目录，与原程序一致。
- 转移后目标目录里不会出现源目录内的 junction / 符号链接（会被跳过并在完成弹窗里告警）：链接指向的真实目录通常会被同一个程序按项目转移或删除，重建出来也是悬空链接。随之而来的结果是"文档"里的 `My Music` / `My Pictures` / `My Videos` 三个 Windows 默认兼容链接不会出现在目标里，也不会随"恢复"回来——对应的 `Music` / `Pictures` / `Videos` 目录与注册表路径都指向真实位置，数据不受影响。
- 执行结束会结束 `explorer.exe`（与原程序一致），桌面可能短暂刷新。
- 重解析点告警的**归因措辞**会退化：.NET Framework 4.8 的 `Directory.Delete` 删链接失败时只抛 `IOException`（HResult 固定 `0x80131620`、无内层异常），真实 Win32 码只在本地化消息文本里，因此归因表覆盖了错误码 + 中英文常见措辞（"拒绝访问 / 访问被拒绝 / access is denied"、"另一进程 / 正在使用 / in use"、"参数错误 / invalid parameter"）。**在英文系统或未覆盖的措辞下，会显示"错误码 0x1620"这类兜底文案**——原因不够直观，但不会影响删除行为与"请手动清理"的处置指引（backlog，见下）。
- 源目录存在**多个**残留项时，`已跳过无法删除的重解析点（…），源目录未删除干净，请手动清理：…` 只会点名"摘不掉的链接"；若同一次删除里还有被拒的普通只读文件（`Directory.Delete` 报错但被降级吞掉），清单不会列出它，需用户按"请手动清理"自行排查残留（P3，backlog）。
- 完成弹窗在有"（提示：…）"时已改用**警告图标**，但主窗口状态栏文字仍沿用绿色配色（状态栏本身是 Collapsed 隐藏状态），两者观感不一致——属记录项，不影响判定逻辑。
- **目录显示名的写入只在中文系统上发生**。程序会把 `Desktop.ini` 的 `LocalizedResourceName` 从系统资源引用（`@%SystemRoot%\system32\shell32.dll,-21796` 这种）改写成直接中文名（"收藏夹""文档"…），以绕开新版 Windows 上个别资源 ID 不再返回中文的问题。该改写被限制在 `CurrentUICulture` 为 `zh` 时才执行：英文/日文等系统上会保留原有资源引用，由 Explorer 按系统语言自行解析——否则中文名会盖住本该显示为 `Documents` / `ドキュメント` 的名字。
- 删除源目录阶段失败时仍走"操作失败"弹窗（`LastError`），即使复制与注册表都已生效。这是有意保留的：源没删掉意味着"目录还在原处、注册表已指向新位置"，属需要用户知情的不一致状态。只有"重解析点摘不掉"这一种情形被降级为告警 + `请手动清理`。
- 恢复时会对 Win10+ 的 GUID 值名执行 `DeleteValue`（`{F42EE2D3-…}` 等），回落到名称值写法（`Personal` 等），与原程序一致。系统若原本只依赖 GUID 值，恢复后由 Explorer 重新按名称值解析。
- 未启用长路径（`longPathAware`）：单条路径超过 260 字符时复制/删除会抛 `PathTooLongException`，与原程序一致。用户目录层级通常远低于该阈值。


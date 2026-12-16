using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using UserDM.Wpf.Models;
using UserDM.Wpf.Services;

namespace UserDM.Wpf
{
    /// <summary>
    /// 主窗口：目录列表、控件布局、状态文案与全部交互行为。
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly AppSettings _settings;
        private readonly ObservableCollection<DirectoryItem> _items;
        private readonly List<string> _availableLetters;
        private readonly string _iniFileName;

        private string _recommendedPath = string.Empty;
        private string _destination = string.Empty;
        private string _normalStatus = Strings.StatusDefaultReady;
        private bool _operationBlocked = false;
        private bool _initializing = true;
        private bool _destinationInvalid = false;
        private bool _syncingSelectAll = false;
        private bool _isBusy = false;

        private ScrollViewer _listScrollViewer = null;

        public MainWindow(AppSettings settings)
        {
            InitializeComponent();
            _settings = settings;
            _items = new ObservableCollection<DirectoryItem>();
            _availableLetters = new List<string>();
            _iniFileName = Path.GetFileName(_settings.IniPath);
            FolderListView.ItemsSource = _items;
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            DestinationCombo.Loaded += DestinationCombo_Loaded;
        }

        /// <summary>初始化全部控件与目录列表。</summary>
        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                Title = _settings.Title;

                InitializeDirectoryItems();
                CreateUserDirCheckBox.IsChecked = _settings.UserDir;
                ResolveDestination();

                bool allChecked = true;
                foreach (DirectoryItem item in _items)
                {
                    if (!item.IsChecked)
                    {
                        allChecked = false;
                        break;
                    }
                }
                SelectAllCheckBox.IsChecked = allChecked;

                _initializing = false;
                // 无可用分区时按钮被禁用，而状态条是隐藏的——必须弹窗告知原因，否则用户只看到界面没反应。
                if (_operationBlocked)
                {
                    Controls.DialogWindow.ShowInfo(_normalStatus, _settings.Title,
                        Controls.DialogIcon.Warning, this);
                }
                else if (!SystemService.UsbDetectionAvailable)
                {
                    Controls.DialogWindow.ShowInfo(
                        "无法枚举 USB 设备，目标盘列表可能包含移动磁盘。\r\n请确认所选目标路径是本机固定硬盘，不是 U 盘或移动硬盘。",
                        _settings.Title, Controls.DialogIcon.Warning, this);
                }
            }
            catch (Exception ex)
            {
                // 初始化失败也必须解除初始化态，否则路径校验会被 _initializing 永久跳过。
                _initializing = false;
                StatusLabel.Foreground = FindResource("StatusRedBrush") as Brush;
                StatusLabel.Text = "操作失败：" + ex.Message;
                ShowFailureDialog(StatusLabel.Text);
            }
        }

        /// <summary>按注册表 User Shell Folders 的实际值建立列表数据。</summary>
        private void InitializeDirectoryItems()
        {
            List<DirectoryItem> definitions = Strings.CreateDefinitions();
            HashSet<int> checkedIndexes = new HashSet<int>();
            if (!string.IsNullOrEmpty(_settings.Option))
            {
                string[] parts = _settings.Option.Split('|');
                foreach (string part in parts)
                {
                    int index;
                    if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out index))
                    {
                        checkedIndexes.Add(index);
                    }
                }
            }

            using (RegistryKey userShellKey = Registry.CurrentUser.OpenSubKey(Strings.UserShellFoldersSubKey))
            using (RegistryKey environmentKey = Registry.CurrentUser.OpenSubKey(Strings.EnvironmentSubKey))
            {
                for (int i = 0; i < definitions.Count; i++)
                {
                    DirectoryItem item = definitions[i];
                    bool isEnvironment = string.Equals(item.RegistryKey, Strings.EnvironmentSubKey, StringComparison.OrdinalIgnoreCase);
                    RegistryKey key = isEnvironment ? environmentKey : userShellKey;
                    string registered = string.Empty;
                    if (key != null)
                    {
                        object value = key.GetValue(item.ValueName, null);
                        if (value != null)
                        {
                            registered = Convert.ToString(value);
                        }
                    }
                    string current = string.IsNullOrEmpty(registered)
                        ? item.DefaultPathExpanded
                        : Environment.ExpandEnvironmentVariables(registered);
                    item.CurrentPath = current;
                    item.TargetPath = current;
                    if (!string.IsNullOrEmpty(current))
                    {
                        item.LeafName = Strings.GetLeafName(current);
                    }
                    item.IsChecked = checkedIndexes.Contains(i);
                    item.PropertyChanged += DirectoryItem_PropertyChanged;
                    _items.Add(item);
                }
            }
        }

        /// <summary>识别可用目标盘并解析 Destination 配置，设置各状态文案。</summary>
        private void ResolveDestination()
        {
            int fixedCount = SystemService.GetFixedDriveCount();
            if (fixedCount == 0)
            {
                BlockOperations(Strings.StatusNoDrive);
                return;
            }

            if (fixedCount == 1)
            {
                BlockOperations(Strings.StatusOnePartition);
                return;
            }

            _availableLetters.Clear();
            _availableLetters.AddRange(SystemService.GetFixedNonUsbDriveLetters());

            if (_availableLetters.Count == 0)
            {
                BlockOperations(Strings.StatusNoUsablePartition);
                return;
            }

            _recommendedPath = _availableLetters[0] + @":\UserData";
            DestinationCombo.Items.Clear();
            foreach (string letter in _availableLetters)
            {
                DestinationCombo.Items.Add(letter + @":\UserData");
            }

            string configured = _settings.Destination;
            if (IsValidDestination(configured))
            {
                _destination = configured;
                _normalStatus = string.Format(Strings.StatusIniReady, _iniFileName);
                RecommendPathCheckBox.IsChecked = false;
                DestinationCombo.IsEnabled = true;
                DestinationCombo.Text = configured;
            }
            else if (configured == "?" || string.IsNullOrEmpty(configured) ||
                     string.Equals(configured, "auto", StringComparison.OrdinalIgnoreCase))
            {
                _destination = _recommendedPath;
                _normalStatus = configured == "?" ? Strings.StatusDefaultReady
                    : string.Format(Strings.StatusIniReady, _iniFileName);
                RecommendPathCheckBox.IsChecked = true;
                DestinationCombo.IsEnabled = false;
                DestinationCombo.Text = _recommendedPath;
            }
            else
            {
                _normalStatus = string.Format(
                    _settings.NoDriveKeep ? Strings.StatusIniPathInvalidKeep : Strings.StatusIniPathInvalidOther,
                    configured);
                if (_settings.NoDriveKeep)
                {
                    _destination = string.Empty;
                    RecommendPathCheckBox.IsChecked = false;
                    DestinationCombo.IsEnabled = false;
                    DestinationCombo.Text = configured;
                    DestinationCombo.Foreground = FindResource("StatusRedBrush") as Brush;
                    StatusLabel.Foreground = FindResource("StatusRedBrush") as Brush;
                }
                else
                {
                    _destination = _recommendedPath;
                    RecommendPathCheckBox.IsChecked = true;
                    DestinationCombo.IsEnabled = false;
                    DestinationCombo.Text = _recommendedPath;
                    StatusLabel.Foreground = FindResource("StatusWarnBrush") as Brush;
                }
            }

            UpdateTargets();
            StatusLabel.Text = _normalStatus;
        }

        /// <summary>路径校验：盘符必须在可用固定磁盘集合内，且仅一级英文/数字目录。</summary>
        private bool IsValidDestination(string path)
        {
            if (string.IsNullOrEmpty(path) || _availableLetters.Count == 0)
            {
                return false;
            }
            if (!Regex.IsMatch(path, @"^[A-Za-z]:\\[A-Za-z0-9]+$", RegexOptions.CultureInvariant))
            {
                return false;
            }
            return _availableLetters.Contains(path.Substring(0, 1).ToUpperInvariant());
        }

        /// <summary>根据当前目标根与"创建当前用户目录"状态刷新列表第三列。</summary>
        private void UpdateTargets()
        {
            foreach (DirectoryItem item in _items)
            {
                if (string.IsNullOrEmpty(_destination))
                {
                    item.TargetPath = item.CurrentPath;
                    continue;
                }

                string leaf = string.IsNullOrEmpty(item.LeafName)
                    ? Strings.GetLeafName(item.DefaultPathExpanded)
                    : item.LeafName;
                string suffix = CreateUserDirCheckBox.IsChecked == true
                    ? Environment.UserName + "\\" + leaf
                    : leaf;
                item.TargetPath = _destination.TrimEnd('\\') + "\\" + suffix;
            }
        }

        /// <summary>无可用磁盘时禁用操作控件。</summary>
        private void BlockOperations(string normalStatus)
        {
            _operationBlocked = true;
            _normalStatus = normalStatus;
            _destination = string.Empty;
            StatusLabel.Foreground = FindResource("StatusRedBrush") as Brush;
            StatusLabel.Text = normalStatus;
            // 只禁用这些控件：创建当前用户目录、开始转移、推荐转移路径、目标路径 Combo。
            StartTransferButton.IsEnabled = false;
            RecommendPathCheckBox.IsEnabled = false;
            CreateUserDirCheckBox.IsEnabled = false;
            DestinationCombo.IsEnabled = false;
        }

        private void SetStatus(string text)
        {
            StatusLabel.Text = text;
        }

        /// <summary>后台线程的状态回调：切回 UI 线程再更新控件（遮罩文案同步显示当前项目）。</summary>
        private void SetStatusFromWorker(string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<string>(SetStatusFromWorker), text);
                return;
            }
            SetStatus(text);
            if (_isBusy)
            {
                BusyText.Text = text;
            }
        }

        /// <summary>后台线程报告进度：切回 UI 线程更新量化进度条。</summary>
        private void SetProgressFromWorker(int current, int total)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<int, int>(SetProgressFromWorker), current, total);
                return;
            }
            if (total <= 0)
            {
                return;
            }
            BusyProgressBar.IsIndeterminate = false;
            BusyProgressBar.Maximum = total;
            BusyProgressBar.Value = current;
            BusyPercentText.Text = current + " / " + total;
        }

        /// <summary>工作线程可能改写了目录项的当前路径，回到 UI 线程后统一刷新列表。</summary>
        private void RefreshItemPaths()
        {
            foreach (DirectoryItem item in _items)
            {
                item.NotifyPathChanged();
            }
        }

        /// <summary>显示处理中遮罩，阻止界面交互。</summary>
        private void ShowBusy(string text)
        {
            _isBusy = true;
            BusyText.Text = text;
            BusyProgressBar.IsIndeterminate = true;
            BusyProgressBar.Value = 0;
            BusyPercentText.Text = string.Empty;
            BusyOverlay.Visibility = Visibility.Visible;
        }

        private void HideBusy()
        {
            _isBusy = false;
            BusyOverlay.Visibility = Visibility.Collapsed;
        }

        /// <summary>处理期间禁止关闭窗口，避免复制被中断后目标目录停在半完成状态。</summary>
        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            if (_isBusy)
            {
                e.Cancel = true;
            }
        }

        /// <summary>操作期间禁用控件；无可用磁盘时仅转移相关控件保持禁用。</summary>
        private void SetControlsEnabled(bool enabled)
        {
            bool transferEnabled = enabled && !_operationBlocked;
            FolderListView.IsEnabled = enabled;
            SelectAllCheckBox.IsEnabled = enabled;
            RestoreButton.IsEnabled = enabled;
            StartTransferButton.IsEnabled = transferEnabled;
            RecommendPathCheckBox.IsEnabled = transferEnabled;
            CreateUserDirCheckBox.IsEnabled = transferEnabled;
            DestinationCombo.IsEnabled = transferEnabled && RecommendPathCheckBox.IsChecked != true;
        }

        /// <summary>程序位于桌面且勾选了桌面项时的警告。</summary>
        private bool CheckDesktopLocation()
        {
            try
            {
                string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory).TrimEnd('\\');
                if (string.IsNullOrEmpty(desktop))
                {
                    return true;
                }
                // 必须按目录边界比较：D:\Desktop2 不在 D:\Desktop 里，用 StartsWith 会误判。
                bool onDesktop = string.Equals(appDir, desktop, StringComparison.OrdinalIgnoreCase)
                    || appDir.StartsWith(desktop + "\\", StringComparison.OrdinalIgnoreCase);
                if (!onDesktop)
                {
                    return true;
                }
                foreach (DirectoryItem item in _items)
                {
                    if (string.Equals(item.ValueName, "Desktop", StringComparison.OrdinalIgnoreCase) && item.IsChecked)
                    {
                        bool result = Controls.DialogWindow.Show(Strings.DesktopWarning, _settings.Title,
                            Controls.DialogButtons.YesNo, Controls.DialogIcon.Warning, defaultYes: false, owner: this);
                        return result;
                    }
                }
            }
            catch (Exception)
            {
                return true;
            }
            return true;
        }

        /// <summary>
        /// 失败提示：状态文本不可见，失败时用统一风格弹窗告知原因。
        /// </summary>
        private void ShowFailureDialog(string message)
        {
            try
            {
                Controls.DialogWindow.ShowInfo(message, _settings.Title, Controls.DialogIcon.Error, this);
            }
            catch (Exception)
            {
                // 弹窗失败不能影响主流程，错误信息仍写入状态文本。
            }
        }

        /// <summary>
        /// 完成提示：与失败弹窗对称，操作完成或无事可做时也给出可见反馈。
        /// hasWarning 为 true 时改用警告图标——此时文案里带着"（提示：…）"，说明有数据没转移、
        /// 或有残留没删干净，继续用绿色信息图标会让用户以为彻底成功。
        /// 无事可做的两种分支（未勾选/路径相同、已是默认值）即使 Warning 非空也保持信息图标：
        /// 那种场景用户什么都没做成，没有"警告"可言。
        /// </summary>
        private void ShowInfoDialog(string message, bool hasWarning)
        {
            try
            {
                Controls.DialogWindow.ShowInfo(message, _settings.Title,
                    hasWarning ? Controls.DialogIcon.Warning : Controls.DialogIcon.Information, this);
            }
            catch (Exception)
            {
                // 弹窗失败不能影响主流程。
            }
        }

        /// <summary>执行转移。</summary>
        private async void DoTransfer()
        {
            if (_destinationInvalid)
            {
                StatusLabel.Foreground = FindResource("StatusRedBrush") as Brush;
                StatusLabel.Text = "目标路径不合法，请修正后再执行转移！";
                ShowFailureDialog(StatusLabel.Text);
                return;
            }

            if (_operationBlocked || !CheckDesktopLocation())
            {
                return;
            }

            bool confirm = Controls.DialogWindow.Show(Strings.TransferConfirm, _settings.Title,
                Controls.DialogButtons.YesNo, Controls.DialogIcon.Question, defaultYes: false, owner: this);
            if (!confirm)
            {
                return;
            }

            // 复制在后台线程执行：目录项快照与参数先取好，避免工作线程访问可变状态。
            string destination = _destination;
            string cnDiy = _settings.CnDiy;
            List<DirectoryItem> targets = new List<DirectoryItem>(_items);
            string failureMessage = null;
            string infoMessage = null;
            bool infoWarning = false;

            SetControlsEnabled(false);
            ShowBusy(Strings.BusyPreparing);
            StatusLabel.Foreground = FindResource("StatusRedBrush") as Brush;
            try
            {
                TransferService service = new TransferService(SetStatusFromWorker, SetProgressFromWorker);
                bool changed = await Task.Run(() => service.Transfer(targets, destination, cnDiy));
                RefreshItemPaths();
                if (service.LastError != null)
                {
                    string errorStatus = service.LastError + "（已完成的项目不会回退，请检查目标盘）";
                    _normalStatus = errorStatus;
                    StatusLabel.Foreground = FindResource("StatusRedBrush") as Brush;
                    StatusLabel.Text = errorStatus;
                    failureMessage = errorStatus;
                }
                else
                {
                    _normalStatus = changed ? Strings.StatusTransferDone : Strings.StatusNothingToDo;
                    if (service.Warning != null)
                    {
                        _normalStatus = _normalStatus + "（提示：" + service.Warning + "）";
                    }
                    string done = _normalStatus + "！";
                    StatusLabel.Foreground = FindResource("StatusGreenBrush") as Brush;
                    StatusLabel.Text = done;
                    // 只有"确实做了事、但留有提示"时才升级成警告图标；无事可做保持信息图标。
                    infoMessage = done;
                    infoWarning = changed && service.Warning != null;
                }
            }
            catch (Exception ex)
            {
                StatusLabel.Foreground = FindResource("StatusRedBrush") as Brush;
                StatusLabel.Text = "操作失败：" + ex.Message;
                failureMessage = StatusLabel.Text;
            }
            finally
            {
                // 先收起进度遮罩再弹结果框：否则结果弹窗出现时进度卡片还留在后面。
                HideBusy();
                SetControlsEnabled(true);
            }

            if (failureMessage != null)
            {
                ShowFailureDialog(failureMessage);
            }
            else if (infoMessage != null)
            {
                ShowInfoDialog(infoMessage, infoWarning);
            }
        }

        /// <summary>恢复到系统默认值，带确认对话框。</summary>
        private async void DoRestore()
        {
            // 恢复是把数据搬回系统默认位置，程序在桌面不影响结果，无需桌面位置检查。
            bool confirm = Controls.DialogWindow.Show(Strings.RestoreConfirm, _settings.Title,
                Controls.DialogButtons.YesNo, Controls.DialogIcon.Question, defaultYes: true, owner: this);
            if (!confirm)
            {
                return;
            }

            List<DirectoryItem> targets = new List<DirectoryItem>(_items);
            string failureMessage = null;
            string infoMessage = null;
            bool infoWarning = false;

            SetControlsEnabled(false);
            ShowBusy(Strings.BusyPreparing);
            StatusLabel.Foreground = FindResource("StatusRedBrush") as Brush;
            try
            {
                TransferService service = new TransferService(SetStatusFromWorker, SetProgressFromWorker);
                bool changed = await Task.Run(() => service.Restore(targets));
                RefreshItemPaths();
                if (service.LastError != null)
                {
                    string errorStatus = service.LastError + "（已恢复的项目不会回退，请检查当前目录）";
                    _normalStatus = errorStatus;
                    StatusLabel.Foreground = FindResource("StatusRedBrush") as Brush;
                    StatusLabel.Text = errorStatus;
                    failureMessage = errorStatus;
                }
                else
                {
                    _normalStatus = changed ? Strings.StatusRestoreDone : Strings.StatusRestoreNothing;
                    if (service.Warning != null)
                    {
                        _normalStatus = _normalStatus + "（提示：" + service.Warning + "）";
                    }
                    StatusLabel.Foreground = FindResource("StatusGreenBrush") as Brush;
                    StatusLabel.Text = _normalStatus;
                    // 同转移方向：有"（提示：…）"且确实做了事时用警告图标。
                    infoMessage = _normalStatus;
                    infoWarning = changed && service.Warning != null;
                }
            }
            catch (Exception ex)
            {
                StatusLabel.Foreground = FindResource("StatusRedBrush") as Brush;
                StatusLabel.Text = "操作失败：" + ex.Message;
                failureMessage = StatusLabel.Text;
            }
            finally
            {
                // 先收起进度遮罩再弹结果框：否则结果弹窗出现时进度卡片还留在后面。
                HideBusy();
                SetControlsEnabled(true);
            }

            if (failureMessage != null)
            {
                ShowFailureDialog(failureMessage);
            }
            else if (infoMessage != null)
            {
                ShowInfoDialog(infoMessage, infoWarning);
            }
        }

        // ---------------- 事件处理 ----------------

        private bool _isAdjustingColumns = false;

        /// <summary>
        /// 让"转移路径"最后一列按 ScrollViewer 实际视口宽度精确填满，
        /// 彻底消除 GridView 默认的空白填充列（出现垂直滚动条时同样贴合）。
        /// </summary>
        private void FolderListView_LayoutUpdated(object sender, EventArgs e)
        {
            if (_isAdjustingColumns || FolderListView.ActualWidth < 200)
            {
                return;
            }
            GridView view = FolderListView.View as GridView;
            if (view == null || view.Columns.Count < 3)
            {
                return;
            }
            if (_listScrollViewer == null || _listScrollViewer.ViewportWidth <= 0)
            {
                _listScrollViewer = FindVisualChild<ScrollViewer>(FolderListView);
            }
            ScrollViewer scroll = _listScrollViewer;
            double available;
            if (scroll != null && scroll.ViewportWidth > 0)
            {
                // 预留 2px 像素舍入余量，避免列宽总和恰好等于视口时出现水平滚动条。
                available = scroll.ViewportWidth - 2
                    - view.Columns[0].ActualWidth - view.Columns[1].ActualWidth;
            }
            else
            {
                available = FolderListView.ActualWidth
                    - view.Columns[0].Width - view.Columns[1].Width
                    - SystemParameters.VerticalScrollBarWidth;
            }
            double target = Math.Max(160, available);
            if (Math.Abs(view.Columns[2].Width - target) <= 1)
            {
                return;
            }
            _isAdjustingColumns = true;
            try
            {
                view.Columns[2].Width = target;
            }
            finally
            {
                _isAdjustingColumns = false;
            }
        }

        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                T found = child as T;
                if (found != null)
                {
                    return found;
                }
                found = FindVisualChild<T>(child);
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        /// <summary>单项勾选变化后回算"全选"框状态，避免手动勾满后全选框仍为空。</summary>
        private void DirectoryItem_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "IsChecked" || _syncingSelectAll || _initializing)
            {
                return;
            }
            bool allChecked = _items.Count > 0;
            foreach (DirectoryItem item in _items)
            {
                if (!item.IsChecked)
                {
                    allChecked = false;
                    break;
                }
            }
            _syncingSelectAll = true;
            try
            {
                SelectAllCheckBox.IsChecked = allChecked;
            }
            finally
            {
                _syncingSelectAll = false;
            }
        }

        private void SelectAllCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (_initializing || _syncingSelectAll)
            {
                return;
            }
            _syncingSelectAll = true;
            try
            {
                foreach (DirectoryItem item in _items)
                {
                    item.IsChecked = true;
                }
            }
            finally
            {
                _syncingSelectAll = false;
            }
        }

        private void SelectAllCheckBox_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_initializing || _syncingSelectAll)
            {
                return;
            }
            _syncingSelectAll = true;
            try
            {
                foreach (DirectoryItem item in _items)
                {
                    item.IsChecked = false;
                }
            }
            finally
            {
                _syncingSelectAll = false;
            }
        }

        private void CreateUserDirCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!_initializing)
            {
                UpdateTargets();
            }
        }

        private void RecommendPathCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (_initializing)
            {
                return;
            }
            DestinationCombo.IsEnabled = false;
            if (!string.IsNullOrEmpty(_recommendedPath))
            {
                DestinationCombo.Text = _recommendedPath;
            }
        }

        private void RecommendPathCheckBox_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_initializing)
            {
                return;
            }
            DestinationCombo.IsEnabled = true;
            if (!string.IsNullOrEmpty(_recommendedPath))
            {
                DestinationCombo.Text = _recommendedPath;
            }
        }

        /// <summary>WPF ComboBox 没有 TextChanged 事件，订阅其模板内可编辑文本框。</summary>
        private void DestinationCombo_Loaded(object sender, RoutedEventArgs e)
        {
            TextBox textBox = DestinationCombo.Template.FindName("PART_EditableTextBox", DestinationCombo) as TextBox;
            if (textBox != null)
            {
                textBox.TextChanged += DestinationCombo_TextChanged;
            }
        }

        private void DestinationCombo_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_initializing || _operationBlocked)
            {
                return;
            }
            string text = DestinationCombo.Text.Trim();
            bool valid = IsValidDestination(text);
            DestinationCombo.Foreground = FindResource(valid ? "StatusGreenBrush" : "StatusRedBrush") as Brush;
            if (valid)
            {
                _destinationInvalid = false;
                _destination = text;
                CreateUserDirCheckBox.IsEnabled = true;
                UpdateTargets();
            }
            else
            {
                _destination = string.Empty;
                _destinationInvalid = true;
                CreateUserDirCheckBox.IsEnabled = false;
                CreateUserDirCheckBox.IsChecked = false;
                UpdateTargets();
            }
        }

        private void StartTransferButton_Click(object sender, RoutedEventArgs e)
        {
            DoTransfer();
        }

        private void RestoreButton_Click(object sender, RoutedEventArgs e)
        {
            DoRestore();
        }
    }
}

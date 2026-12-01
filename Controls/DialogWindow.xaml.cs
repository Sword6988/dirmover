using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace UserDM.Wpf.Controls
{
    /// <summary>对话框按钮组合。</summary>
    public enum DialogButtons
    {
        Ok,
        YesNo
    }

    /// <summary>对话框图标语义。</summary>
    public enum DialogIcon
    {
        Information,
        Question,
        Warning,
        Error
    }

    /// <summary>
    /// 与主程序 UI 风格一致的自绘对话框：圆角卡片、彩色图标徽章、
    /// Win11 主/次按钮。替代系统 MessageBox。
    /// </summary>
    public partial class DialogWindow : Window
    {
        /// <summary>YesNo 时为"是"，Ok 时为"确定"；点击关闭按钮/Esc 为 false。</summary>
        public bool Confirmed { get; private set; }

        public DialogWindow(string message, string title, DialogButtons buttons, DialogIcon icon, bool defaultYes)
        {
            InitializeComponent();
            TitleText.Text = title;
            MessageText.Text = message;
            ConfigureIcon(icon);
            ConfigureButtons(buttons, defaultYes);
            Loaded += DialogWindow_Loaded;
        }

        /// <summary>
        /// SizeToContent=Height 时 WPF 会在内容测量前算好 CenterOwner 的位置，
        /// 弹窗会偏下；在 Loaded 时按实际尺寸重算一次，避免可见跳动。
        /// </summary>
        private void DialogWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (Owner == null)
            {
                // 置顶已在显示前设置，这里只需把键盘焦点拿过来（Enter/Esc 才能生效）。
                Activate();
                return;
            }
            if (WindowStartupLocation != WindowStartupLocation.CenterOwner)
            {
                return;
            }
            Left = Owner.Left + (Owner.ActualWidth - ActualWidth) / 2;
            Top = Owner.Top + (Owner.ActualHeight - ActualHeight) / 2;
        }

        private void ConfigureIcon(DialogIcon icon)
        {
            string glyph;
            Color accent;
            Color tint;
            switch (icon)
            {
                case DialogIcon.Warning:
                    glyph = "\uE7BA";
                    accent = Color.FromRgb(0x9C, 0x65, 0x00);
                    tint = Color.FromRgb(0xFF, 0xF4, 0xCE);
                    break;
                case DialogIcon.Error:
                    glyph = "\uE783";
                    accent = Color.FromRgb(0xC4, 0x2B, 0x1C);
                    tint = Color.FromRgb(0xFD, 0xE7, 0xE9);
                    break;
                case DialogIcon.Question:
                    glyph = "\uE9CE";
                    accent = Color.FromRgb(0x00, 0x67, 0xC0);
                    tint = Color.FromRgb(0xE8, 0xF2, 0xFF);
                    break;
                default:
                    glyph = "\uE946";
                    accent = Color.FromRgb(0x00, 0x67, 0xC0);
                    tint = Color.FromRgb(0xE8, 0xF2, 0xFF);
                    break;
            }
            IconGlyph.Text = glyph;
            IconGlyph.Foreground = new SolidColorBrush(accent);
            IconBadge.Background = new SolidColorBrush(tint);
        }

        private void ConfigureButtons(DialogButtons buttons, bool defaultYes)
        {
            if (buttons == DialogButtons.Ok)
            {
                YesButton.Visibility = Visibility.Collapsed;
                NoButton.Visibility = Visibility.Collapsed;
                OkButton.IsDefault = true;
                OkButton.IsCancel = true;
            }
            else
            {
                OkButton.Visibility = Visibility.Collapsed;
                if (defaultYes)
                {
                    YesButton.IsDefault = true;
                }
                else
                {
                    NoButton.IsDefault = true;
                }
                NoButton.IsCancel = true;
            }
        }

        private void YesButton_Click(object sender, RoutedEventArgs e)
        {
            Confirmed = true;
            Close();
        }

        private void NoButton_Click(object sender, RoutedEventArgs e)
        {
            Confirmed = false;
            Close();
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            Confirmed = true;
            Close();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Confirmed = false;
            Close();
        }

        private void HeaderBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                    // 双击等场景 DragMove 可能抛出，忽略即可。
                }
            }
        }

        /// <summary>
        /// 指定归属窗口：有主窗口时居中于主窗口；启动期主窗口尚未创建，
        /// 只能置顶，否则弹窗会被其它程序窗口盖住，用户以为程序没有反应。
        /// </summary>
        private void PrepareOwner(Window owner)
        {
            if (owner != null && owner.IsVisible)
            {
                Owner = owner;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
                return;
            }
            Topmost = true;
        }

        /// <summary>显示 YesNo 确认框，返回是否选择"是"，并居中于指定父窗口。</summary>
        public static bool Show(string message, string title, DialogButtons buttons, DialogIcon icon, bool defaultYes, Window owner)
        {
            DialogWindow window = new DialogWindow(message, title, buttons, icon, defaultYes);
            window.PrepareOwner(owner);
            window.ShowDialog();
            return window.Confirmed;
        }

        /// <summary>显示单按钮（确定）提示框；没有主窗口可依附时（启动期）自动置顶显示。</summary>
        public static void ShowInfo(string message, string title, DialogIcon icon)
        {
            ShowInfo(message, title, icon, null);
        }

        /// <summary>显示单按钮（确定）提示框，并居中于指定父窗口。</summary>
        public static void ShowInfo(string message, string title, DialogIcon icon, Window owner)
        {
            DialogWindow window = new DialogWindow(message, title, DialogButtons.Ok, icon, true);
            window.PrepareOwner(owner);
            window.ShowDialog();
        }
    }
}

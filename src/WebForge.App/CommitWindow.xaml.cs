using System.Windows;
using System.Windows.Input;
using WebForge.App.ViewModels;

namespace WebForge.App;

public partial class CommitWindow : Window
{
    private readonly MainViewModel _mainVm;

    public CommitWindow(MainViewModel mainVm)
    {
        InitializeComponent();
        _mainVm = mainVm;
        Owner = Application.Current.MainWindow;

        // 加载变更文件列表
        LoadChangedFiles();
    }

    private void LoadChangedFiles()
    {
        if (_mainVm.Git == null) return;
        var status = _mainVm.Git.GetStatus();
        LstChangedFiles.ItemsSource = status;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) return;
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

    private void QuickMsg_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is string msg)
        {
            TxtMessage.Text = msg;
            TxtMessage.Focus();
            TxtMessage.CaretIndex = TxtMessage.Text.Length;
        }
    }

    private async void BtnCommit_Click(object sender, RoutedEventArgs e)
    {
        var message = TxtMessage.Text.Trim();
        if (string.IsNullOrWhiteSpace(message))
        {
            TxtStatus.Text = "❌ 请输入提交信息";
            TxtStatus.Foreground = FindResource("ErrorBrush") as System.Windows.Media.Brush;
            return;
        }

        BtnCommit.IsEnabled = false;
        TxtStatus.Text = "⏳ 正在提交...";
        TxtStatus.Foreground = FindResource("TextDimBrush") as System.Windows.Media.Brush;

        // libgit2 全量 stage 大 Vault 会卡 UI，移到后台线程
        var result = await Task.Run(() => _mainVm.DoCommit(message));

        if (result.Success)
        {
            TxtStatus.Text = $"✅ {result.Message}";
            TxtStatus.Foreground = FindResource("SuccessBrush") as System.Windows.Media.Brush;
            _ = CloseAfterDelay();
        }
        else
        {
            TxtStatus.Text = $"❌ {result.Message}";
            TxtStatus.Foreground = FindResource("ErrorBrush") as System.Windows.Media.Brush;
            BtnCommit.IsEnabled = true;
        }
    }

    private async Task CloseAfterDelay()
    {
        await Task.Delay(800);
        Dispatcher.Invoke(Close);
    }
}

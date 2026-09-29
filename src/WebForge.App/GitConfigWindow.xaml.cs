using System.Windows;
using System.Windows.Input;
using WebForge.App.ViewModels;

namespace WebForge.App;

public partial class GitConfigWindow : Window
{
    private readonly MainViewModel _mainVm;

    public GitConfigWindow(MainViewModel mainVm)
    {
        InitializeComponent();
        _mainVm = mainVm;
        Owner = Application.Current.MainWindow;

        // 加载已有配置
        var sync = _mainVm.Sync;
        if (!string.IsNullOrWhiteSpace(sync.RemoteUrl))
            TxtRemoteUrl.Text = sync.RemoteUrl;
        if (!string.IsNullOrWhiteSpace(sync.Token))
            TxtToken.Password = sync.Token;
        TxtBranch.Text = string.IsNullOrWhiteSpace(sync.Branch) ? "main" : sync.Branch;
        ChkAutoCommit.IsChecked = sync.AutoCommit;
        ChkAutoPull.IsChecked = sync.AutoPull;
        // 已在配置里放宽过的主机（github.com）→ 默认勾选
        ChkInsecureTls.IsChecked = _mainVm.Git?.HasInsecureTlsHosts == true;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) return;
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        var url = TxtRemoteUrl.Text.Trim();
        var token = TxtToken.Password.Trim();
        var branch = TxtBranch.Text.Trim();

        if (string.IsNullOrWhiteSpace(url) || !url.Contains("github.com"))
        {
            TxtStatus.Text = "❌ 请输入有效的 GitHub 仓库地址";
            TxtStatus.Foreground = FindResource("ErrorBrush") as System.Windows.Media.Brush;
            return;
        }

        if (string.IsNullOrWhiteSpace(token) || token.Length < 10)
        {
            TxtStatus.Text = "❌ 请输入有效的 Personal Access Token";
            TxtStatus.Foreground = FindResource("ErrorBrush") as System.Windows.Media.Brush;
            return;
        }

        if (string.IsNullOrWhiteSpace(branch))
            branch = "main";

        BtnSave.IsEnabled = false;
        TxtStatus.Text = "⏳ 正在验证并初始化 Git...";
        TxtStatus.Foreground = FindResource("TextDimBrush") as System.Windows.Media.Brush;

        try
        {
            // 保存到 SyncViewModel
            _mainVm.Sync.RemoteUrl = url;
            _mainVm.Sync.Token = token;
            _mainVm.Sync.Branch = branch;
            _mainVm.Sync.AutoCommit = ChkAutoCommit.IsChecked == true;
            _mainVm.Sync.AutoPull = ChkAutoPull.IsChecked == true;

            // 初始化 Git
            if (_mainVm.Git == null && _mainVm.Vault != null)
            {
                _mainVm.InitializeGit();
            }

            if (_mainVm.Git != null)
            {
                // TLS 策略：默认严格校验；仅在用户显式勾选时对 github.com 放宽
                _mainVm.Git.SetInsecureTlsHosts(ChkInsecureTls.IsChecked == true
                    ? new List<string> { "github.com" } : []);

                var result = await _mainVm.Git.InitializeAsync(url, token, branch);
                if (result.Success)
                {
                    // 持久化到 VaultConfig（下次打开自动恢复）
                    if (_mainVm.Vault != null)
                    {
                        _mainVm.Vault.Config.GitHubRemoteUrl = url;
                        _mainVm.Vault.Config.GitHubBranch = branch;
                        _mainVm.Vault.Config.AutoCommit = ChkAutoCommit.IsChecked == true;
                        _mainVm.Vault.Config.AutoPullOnStartup = ChkAutoPull.IsChecked == true;
                        _mainVm.Vault.SaveConfig();

                        // 立即应用自动提交设置（不再是无效果的死控件）
                        if (ChkAutoCommit.IsChecked == true)
                            _mainVm.Git.StartAutoCommit(_mainVm.Vault.Config.AutoCommitDelaySeconds);
                        else
                            _mainVm.Git.StopAutoCommit();
                    }

                    _mainVm.IsSyncConfigured = true;
                    _mainVm.SyncStatus = "Git ✓";
                    TxtStatus.Text = "✅ 配置成功！可以 Push/Pull 了";
                    TxtStatus.Foreground = FindResource("SuccessBrush") as System.Windows.Media.Brush;

                    await Task.Delay(1000);
                    Close();
                }
                else
                {
                    TxtStatus.Text = $"❌ {result.Message}";
                    TxtStatus.Foreground = FindResource("ErrorBrush") as System.Windows.Media.Brush;
                }
            }
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"❌ 配置失败: {ex.Message}";
            TxtStatus.Foreground = FindResource("ErrorBrush") as System.Windows.Media.Brush;
        }
        finally
        {
            BtnSave.IsEnabled = true;
        }
    }
}

using System.Windows;
using System.Windows.Input;
using WebForge.App.ViewModels;

namespace WebForge.App;

public partial class GitHistoryWindow : Window
{
    private readonly MainViewModel _mainVm;

    public GitHistoryWindow(MainViewModel mainVm)
    {
        InitializeComponent();
        _mainVm = mainVm;
        Owner = Application.Current.MainWindow;

        LoadHistory();
    }

    private void LoadHistory()
    {
        if (_mainVm.Git == null) return;

        var branch = _mainVm.Git.GetCurrentBranch();
        TxtBranch.Text = branch;

        var log = _mainVm.Git.GetLog(50);
        TxtCommitCount.Text = log.Count.ToString();
        LstCommits.ItemsSource = log;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) return;
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}

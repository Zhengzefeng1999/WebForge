using System.Windows;
using System.Windows.Input;

namespace WebForge.App;

/// <summary>
/// 通用单输入框对话框 — 替代 WinForms 老式 InputBox，与深色主题一致。
/// </summary>
public partial class PromptWindow : Window
{
    private PromptWindow(string title, string prompt, string defaultValue)
    {
        InitializeComponent();
        TitleText.Text = title;
        PromptText.Text = prompt;
        InputBox.Text = defaultValue;
        Loaded += (_, _) =>
        {
            InputBox.SelectAll();
            InputBox.Focus();
        };
    }

    public string? Result { get; private set; }

    /// <summary>
    /// 显示输入对话框。返回输入内容（取消/关闭返回 null）。
    /// </summary>
    public static string? Show(Window owner, string title, string prompt, string defaultValue = "")
    {
        var win = new PromptWindow(title, prompt, defaultValue) { Owner = owner };
        win.ShowDialog();
        return win.Result;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) return;
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            BtnOk_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        Result = InputBox.Text;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}

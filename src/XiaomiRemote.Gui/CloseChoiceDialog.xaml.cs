using System.Windows;

namespace XiaomiRemote.Gui;

/// <summary>
/// 关闭方式选择对话框：返回托盘 / 退出程序 + “记住我的选择”。
/// DialogResult=true 时读取 <see cref="Choice"/>（"tray" | "exit"）；点 ✕ 取消关闭。
/// </summary>
public partial class CloseChoiceDialog : Window
{
    public string Choice { get; private set; } = "";

    public bool Remember => RememberCheck.IsChecked == true;

    public CloseChoiceDialog()
    {
        InitializeComponent();
    }

    private void OnTrayClick(object sender, RoutedEventArgs e)
    {
        Choice = "tray";
        DialogResult = true;
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        Choice = "exit";
        DialogResult = true;
    }
}

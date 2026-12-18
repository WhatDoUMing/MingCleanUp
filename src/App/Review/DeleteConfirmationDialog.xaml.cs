using System.Windows;

namespace MingCleanUp.Review;

internal sealed partial class DeleteConfirmationDialog : Window
{
    internal DeleteConfirmationDialog(int count, bool purgeOnly)
    {
        InitializeComponent();
        string action = purgeOnly ? "永久清除" : "永久删除";
        Title = $"确认{action}";
        DeleteHeading.Text = $"{action} {count} 项？";
        DeleteWarning.Text = purgeOnly
            ? "选中的隔离条目将被清除，届时无法恢复。"
            : "选中条目将直接从原位置删除，届时无法恢复。";
        DeleteButton.Content = action;
        Loaded += (_, _) =>
        {
            if (ShowActivated)
                CancelDeleteButton.Focus();
        };
    }

    private void AcceptDelete(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}

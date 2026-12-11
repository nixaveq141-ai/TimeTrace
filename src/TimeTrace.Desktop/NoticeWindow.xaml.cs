using System.Windows;

namespace TimeTrace.Desktop;

public partial class NoticeWindow : Window
{
    private NoticeWindow(Window? owner, string title, string message, string action, bool confirmation, bool destructive)
    {
        InitializeComponent();
        if (owner?.IsVisible == true) Owner = owner;
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = title;
        NoticeText.Text = message;
        AcceptAction.Content = action;
        AcceptAction.IsDefault = !confirmation;
        CancelAction.Visibility = confirmation ? Visibility.Visible : Visibility.Collapsed;
        CancelAction.IsDefault = confirmation;
        if (destructive) AcceptAction.Style = (Style)FindResource("DangerButton");

        Loaded += (_, _) =>
        {
            if (confirmation) CancelAction.Focus();
            else AcceptAction.Focus();
        };
    }

    internal static void Inform(Window? owner, string title, string message) =>
        new NoticeWindow(owner, title, message, "确定", confirmation: false, destructive: false).ShowDialog();

    internal static bool Confirm(Window? owner, string title, string message, string action, bool destructive = false) =>
        new NoticeWindow(owner, title, message, action, confirmation: true, destructive).ShowDialog() == true;

    private void AcceptClicked(object sender, RoutedEventArgs args) => DialogResult = true;
}

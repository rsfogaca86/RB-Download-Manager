using System.Windows;

namespace Rbdm.Desktop;

/// <summary>Aviso ou pergunta no visual do aplicativo, no lugar da caixa de mensagem do Windows.</summary>
public partial class MessageDialog : Window
{
    private MessageDialog(string text, string accept, string? cancel)
    {
        InitializeComponent();
        Message.Text = text;
        Yes.Content = accept;
        No.Content = cancel;
        // Sem opção de cancelar, Esc também fecha pelo botão principal.
        No.Visibility = cancel is null ? Visibility.Collapsed : Visibility.Visible;
        Yes.IsCancel = cancel is null;
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;

    /// <summary>Verdadeiro se a pessoa aceitou.</summary>
    internal static bool Show(Window? owner, string text, string accept, string? cancel = null)
    {
        var dialog = new MessageDialog(text, accept, cancel);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dialog.ShowDialog() == true;
    }
}

using System.IO;
using System.Windows;
using Rbdm.Core;

namespace Rbdm.Desktop;

public partial class RemoveDialog : Window
{
    public bool DeleteFile { get; private set; }

    public RemoveDialog(Transfer transfer, bool cancel = false)
    {
        InitializeComponent();
        Target.Text = transfer.Output ?? transfer.DisplayName;
        if (cancel)
        {
            Title = Heading.Text = Ui.T("Cancelar download");
            if (transfer.Received > 0)
                Target.Text += "\n" + string.Format(Ui.T("{0} já baixados serão descartados."), TransferRow.Bytes(transfer.Received));
            Keep.Content = Ui.T("Cancelar download");
            Keep.Style = (Style)FindResource("Danger");
            Back.Content = Ui.T("Voltar");
            Delete.Visibility = Visibility.Collapsed;
            // Enter não descarta o que já foi baixado.
            Loaded += (_, _) => Back.Focus();
            return;
        }
        if (transfer.State == TransferState.Completed && Path.Exists(transfer.Output))
            return;

        Delete.Visibility = Visibility.Collapsed;
        if (transfer.State != TransferState.Completed && Directory.Exists(transfer.WorkDirectory))
        {
            Keep.Content = Ui.T("Remover da fila e descartar partes incompletas");
            Keep.Style = (Style)FindResource("Danger");
        }
    }

    private void RemoveOnly(object sender, RoutedEventArgs e) => DialogResult = true;

    private void RemoveFile(object sender, RoutedEventArgs e)
    {
        DeleteFile = true;
        DialogResult = true;
    }
}

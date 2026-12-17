using System.IO;
using System.Windows;
using Rbdm.Core;

namespace Rbdm.Desktop;

public partial class RemoveDialog : Window
{
    public bool DeleteFile { get; private set; }

    public RemoveDialog(Transfer transfer)
    {
        InitializeComponent();
        Target.Text = transfer.Output ?? transfer.DisplayName;
        if (transfer.State == TransferState.Completed && File.Exists(transfer.Output))
            return;

        Delete.Visibility = Visibility.Collapsed;
        if (transfer.State != TransferState.Completed && Directory.Exists(transfer.WorkDirectory))
            Keep.Content = Ui.T("Remover da fila e descartar partes incompletas");
    }

    private void RemoveOnly(object sender, RoutedEventArgs e) => DialogResult = true;

    private void RemoveFile(object sender, RoutedEventArgs e)
    {
        DeleteFile = true;
        DialogResult = true;
    }
}

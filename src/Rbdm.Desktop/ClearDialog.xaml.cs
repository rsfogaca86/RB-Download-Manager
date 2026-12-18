using System.Windows;
using Rbdm.Core;

namespace Rbdm.Desktop;

/// <summary>Confirma "Limpar todos": diz quantos saem da lista e avisa se algum ainda não terminou.</summary>
public partial class ClearDialog : Window
{
    public ClearDialog(Transfer[] items)
    {
        InitializeComponent();
        Title = Heading.Text = Ui.T("Limpar a lista?");
        Detail.Text = string.Format(Ui.T("{0} downloads saem da lista. Os arquivos já baixados continuam na pasta."), items.Length);
        var unfinished = items.Count(item => item.State != TransferState.Completed);
        if (unfinished > 0)
            Warning.Text = string.Format(Ui.T("{0} ainda não terminaram: serão interrompidos e as partes baixadas, descartadas."), unfinished);
        else
            Warning.Visibility = Visibility.Collapsed;
        CancelButton.Content = Ui.T("Cancelar");
        Confirm.Content = Ui.T("Limpar lista");
        // O padrão é Cancelar: Enter não apaga a lista por engano.
        Loaded += (_, _) => CancelButton.Focus();
    }

    private void ConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}

using System.Net;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using QRCoder;
using Rbdm.Core;

namespace Rbdm.Desktop;

/// <summary>QR Code que leva um download concluído ao celular pela mesma rede. Fechar a janela encerra o acesso.</summary>
public partial class PhoneDialog : Window
{
    private readonly PhoneShare share;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    public PhoneDialog(string path, IPAddress address)
    {
        share = new PhoneShare(path, new PhoneTexts(UserSettings.Current.Language, Ui.T("Pronto para baixar neste aparelho"),
            Ui.T("Este endereço só funciona enquanto a janela do QR Code estiver aberta no computador."), Ui.T("Abrir"), Ui.T("Baixar")), address);
        InitializeComponent();
        Target.Text = System.IO.Path.GetFileName(path);
        Code.Data = Draw(share.Url);
        Steps.Text = Ui.T("Aponte a câmera do celular para o código. O celular precisa estar no mesmo Wi-Fi deste computador.");
        State.Text = Ui.T("Aguardando o celular…");
        Hint.Text = Ui.T("Não abriu? Permita o RBDM no Firewall do Windows. Mantenha esta janela aberta até terminar.");
        timer.Tick += (_, _) => Show(share.Opened, share.Percent, share.Delivered);
        timer.Start();
        Closed += (_, _) => { timer.Stop(); share.Dispose(); };
    }

    internal string Address => share.Url;

    internal void Show(bool opened, double percent, int delivered)
    {
        Progress.Visibility = percent > 0 ? Visibility.Visible : Visibility.Collapsed;
        Progress.Value = percent;
        State.Text = delivered == share.Count ? Ui.T("Enviado. Já pode fechar esta janela.") :
            percent > 0 ? string.Format(Ui.T("Enviando… {0}%"), Math.Floor(percent)) :
            Ui.T(opened ? "O celular abriu a página." : "Aguardando o celular…");
    }

    /// <summary>Os módulos do código num só desenho, sem imagem: fica nítido em qualquer escala da tela.</summary>
    private static Geometry Draw(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var shape = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var pen = shape.Open())
            for (var y = 4; y < data.ModuleMatrix.Count - 4; y++)
                for (var x = 4; x < data.ModuleMatrix.Count - 4; x++)
                {
                    if (!data.ModuleMatrix[y][x]) continue;
                    var from = x;
                    while (x + 1 < data.ModuleMatrix.Count - 4 && data.ModuleMatrix[y][x + 1]) x++;
                    pen.BeginFigure(new Point(from, y), true, true);
                    pen.PolyLineTo([new(x + 1, y), new(x + 1, y + 1.02), new(from, y + 1.02)], false, false);
                }
        shape.Freeze();
        return shape;
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void CopyAddress(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetDataObject(share.Url, true); Copy.Content = Ui.T("Copiado"); }
        catch (System.Runtime.InteropServices.ExternalException) { State.Text = Ui.T("Outro programa está usando a área de transferência. Tente de novo."); }
    }
}

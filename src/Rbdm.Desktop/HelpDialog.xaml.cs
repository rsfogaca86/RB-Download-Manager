using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Rbdm.Desktop;

/// <summary>Mini manual: o que o RBDM faz sozinho e os atalhos que não aparecem na tela.</summary>
public partial class HelpDialog : Window
{
    private static readonly (string Title, string Text)[] Items =
    [
        ("Baixar pelo navegador: Alt + clique",
            "Segure Alt (esquerdo ou direito) ao clicar no link. O RBDM ignora esse download e o navegador baixa normalmente. Vale só para aquele clique."),
        ("Downloads do navegador",
            "Clique no link como sempre. O RBDM assume o download, cancela o do navegador e abre a confirmação na frente. Se o site exigir login ou o servidor recusar, o navegador continua sozinho."),
        ("Conexões e velocidade",
            "O RBDM divide cada arquivo entre as conexões escolhidas em Configurações, de 1 a 32. Se o servidor aceitar menos, o download continua com as que funcionam e um aviso amarelo mostra quantas estão em uso e o motivo."),
        ("YouTube",
            "Clique no botão do RBDM sobre o vídeo, escolha o idioma do áudio e a resolução. Para baixar uma playlist, abra um vídeo dela e use Baixar a playlist inteira."),
        ("YouTube Premium e pedido de confirmação",
            "As resoluções e os idiomas aparecem sem conta. Para ver também os formatos Premium da sua assinatura, clique em Conectar conta do YouTube na lista. Se o YouTube pedir confirmação para baixar, use o mesmo botão."),
        ("Vídeos de outros sites",
            "A detecção já vem ativada. Reproduza o vídeo e o botão do RBDM aparece no player. Para desligar ou religar, use o botão em Vídeos desta aba, no ícone do RBDM no navegador."),
        ("Torrents",
            "Clique em um link magnet ou .torrent no navegador, abra o arquivo .torrent, arraste-o para a janela ou cole o link com Ctrl + N. Escolha os arquivos e a pasta; por padrão, vai para Torrents. Assistir abre o vídeo no player antes de o download acabar, e Copiar magnet gera o link para compartilhar. Na primeira vez, o Windows pode perguntar se o RBDM pode usar a rede: permitir aumenta a velocidade. Depois de concluir, a chave Compartilhando de cada torrent liga e desliga o envio para outras pessoas. Clique com o botão direito no item para procurar mais fontes."),
        ("Janelas anônimas e privativas",
            "Abra Navegadores e clique em Liberar no navegador que você usa. Ele abre a página com a opção, que só você pode ligar, uma única vez. Os downloads feitos nessas janelas continuam aparecendo na lista do RBDM."),
        ("Colar links",
            "Pressione Ctrl + N e cole um ou vários links, um por linha. Também aceita playlists do YouTube e vídeos .m3u8 ou .mpd."),
        ("Bandeja do Windows",
            "Fechar a janela não interrompe os downloads. Para encerrar, clique com o botão direito no ícone perto do relógio e escolha Sair."),
        ("Se o navegador não responder",
            "Abra Navegadores e clique em Atualizar ou Reconectar. Depois recarregue a página.")
    ];

    public HelpDialog()
    {
        InitializeComponent();
        foreach (var (title, text) in Items)
        {
            Topics.Children.Add(new TextBlock
            {
                Text = Ui.T(title), FontWeight = FontWeights.SemiBold, FontSize = 16, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, Topics.Children.Count == 0 ? 4 : 22, 0, 5)
            }.Paint(TextBlock.ForegroundProperty, "Ink"));
            Topics.Children.Add(new TextBlock
            {
                Text = Ui.T(text), TextWrapping = TextWrapping.Wrap, LineHeight = 21
            }.Paint(TextBlock.ForegroundProperty, "Muted"));
        }
        Guide.Visibility = File.Exists(GuidePath) ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => CloseButton.Focus();
    }

    private static string GuidePath => Path.Combine(BrowserSetup.PackageRoot, "LEIA-ME.html");

    private void OpenGuide(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(GuidePath) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { Guide.IsEnabled = false; }
    }
}

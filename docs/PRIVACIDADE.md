# Política de privacidade — RB Download Manager

Última atualização: 23 de dezembro de 2026

O RB Download Manager (RBDM) é um aplicativo para Windows com extensões para Microsoft Edge, Google Chrome, Brave, Opera e Firefox. Esta política vale para o aplicativo e para as extensões.

## Resumo

O RBDM não coleta, não vende e não compartilha dados pessoais. Não há conta, anúncios, telemetria nem rastreamento. Tudo o que a extensão vê fica no seu computador.

## O que a extensão usa e para quê

- **Downloads iniciados no navegador:** endereço (URL), nome do arquivo e tamanho. Servem para entregar o download ao aplicativo RBDM, se a captura automática estiver ligada. Downloads menores que o mínimo escolhido ficam no navegador.
- **Link clicado com o botão direito** ("Baixar com RB Download Manager"): o endereço do link vai para o aplicativo.
- **Páginas de vídeo do YouTube:** o identificador e o título do vídeo aberto vão para o aplicativo, para mostrar os formatos disponíveis e baixar o que você escolher. A extensão não lê histórico, senhas nem o conteúdo de outras páginas.
- **Vídeo do YouTube salvo pelo player:** quando você escolhe uma resolução e o YouTube recusa o download fora do navegador, a extensão copia a imagem e o som que o player da página recebe e os entrega ao aplicativo. As partes ficam em `%LOCALAPPDATA%\RBDM\captura` até o vídeo ficar pronto. Nenhum cookie é usado nesse caminho.
- **Vídeos dos sites que você abre:** para mostrar a seta nos players, a extensão verifica o endereço e o tipo dos arquivos que as páginas carregam e guarda só os de vídeo, na memória do navegador, até a página mudar. Ao abrir a lista, ela lê o começo desses vídeos, no próprio site e sem os seus cookies, para mostrar a resolução. Nada disso vai para o aplicativo antes de você clicar em baixar. A detecção vem ligada; para desligar, clique em "Desativar" no painel da extensão.
- **Vídeos do Facebook e do Instagram:** ao abrir a lista, a extensão também procura no código da página aberta os endereços do mesmo vídeo em outras qualidades. Nada mais da página é guardado.
- **Links magnet e arquivos `.torrent`:** com a captura automática ligada, a extensão percebe o clique num link magnet e entrega o link ao aplicativo. Para um `.torrent`, ela baixa o arquivo do próprio site, com a sessão que você já tem nele, e entrega só o arquivo. Os cookies não saem do navegador.
- **Sua conta do YouTube, só se você autorizar:** ao clicar em "Conectar conta do YouTube", a extensão passa a ler os cookies do YouTube e a enviá-los ao aplicativo RBDM neste computador, para consultar e baixar os formatos da sua conta. Eles ficam na memória e, durante cada consulta ou download, em um arquivo temporário da sua conta do Windows, apagado ao final. Não entram na fila nem no histórico. "Desconectar conta" retira a permissão.
- **Alt + clique:** o aplicativo verifica se a tecla Alt e o botão do mouse foram pressionados num navegador, para deixar aquele download nele. Nenhuma outra tecla é lida.
- **Páginas de filme do Cinema Livre:** o endereço do vídeo, o título e a resolução escolhida vão para o aplicativo quando você clica em baixar. A extensão também lê na página se a sua conta pode ver o filme completo; essa informação não sai da página.
- **Extensão da Chrome Web Store:** não funciona nas páginas do YouTube nem do Cinema Livre e recusa links do YouTube. Os itens sobre esses sites não se aplicam a ela.
- **Janelas anônimas e privativas:** a extensão só funciona nelas se você liberar no navegador. Os downloads feitos ali entram na lista do RBDM como os outros, com nome e endereço, e ficam até você removê-los. A conta do YouTube usada é a dessa janela. Se ela estiver sem login, você pode escolher usar a conta já conectada na janela normal; nesse caso o YouTube associa a consulta e o download a essa conta. A escolha vale até fechar o navegador ou clicar em "Parar de usar a conta".
- **Preferências** (captura automática e tamanho mínimo) e a última mensagem de status ficam guardadas no armazenamento local do navegador.

Essas informações vão só para o aplicativo RBDM instalado no mesmo computador, pela comunicação local do navegador (Native Messaging). A extensão não envia esses dados à internet. Para o RBDM saber se ela está instalada e em dia, a ponte grava nesse computador o nome do navegador, a versão da extensão e a hora do último contato.

## Conexões do aplicativo

O aplicativo só se conecta à internet para:

- baixar os arquivos que você pediu, direto dos endereços de origem;
- consultar os formatos de um vídeo do YouTube e baixá-lo (pelo yt-dlp), com a sua conta só se você tiver autorizado;
- baixar e compartilhar torrents que você adicionou: o aplicativo fala com os rastreadores do torrent, com a rede pública DHT e com outras pessoas que têm o mesmo conteúdo. Todos eles veem o seu endereço IP e qual torrent é, como em qualquer programa de torrent. Você escolhe em Configurações se quer compartilhar após a conclusão;
- entregar um arquivo ao seu celular, quando você abre **Enviar para o celular**: a transferência fica na sua rede local, em um endereço secreto que deixa de valer quando a janela fecha;
- verificar se há versão nova do RBDM nas releases do GitHub;
- baixar, na primeira vez, as ferramentas de vídeo (yt-dlp, FFmpeg e Node.js) dos endereços oficiais, conferindo a assinatura SHA-256 de cada arquivo.

Nenhuma dessas conexões envia dados pessoais ao desenvolvedor. Os serviços acessados (GitHub, YouTube e os sites de onde você baixa) seguem as próprias políticas de privacidade.

## Dados no computador

A fila de downloads, as preferências e os registros de atualização ficam em `%LOCALAPPDATA%\RBDM`, na sua conta do Windows. O player guarda ali a posição em que você parou em cada mídia, sem o nome do arquivo. Ocultar um item só o borra na lista: ele continua na fila e o arquivo, na pasta. Ao desinstalar, essas pastas podem ser apagadas.

## Contato

Dúvidas e pedidos: abra uma issue em https://github.com/rsfogaca86/RB-Download-Manager/issues.

---

# Privacy policy — RB Download Manager (English)

Last updated: December 23, 2026

RB Download Manager (RBDM) does not collect, sell or share personal data. It has no accounts, ads, telemetry or tracking.

The browser extension only handles the download URL, file name and size of downloads started in the browser, links you choose with "Download with RB Download Manager", the ID and title of the YouTube video you open, and the video address, title and resolution of a Cinema Livre film you choose to download. The Chrome Web Store version does not run on YouTube or Cinema Livre pages and refuses YouTube links. This information goes only to the RBDM desktop app installed on the same computer, through the browser's local Native Messaging channel. The extension does not send this data to the internet. Your preferences are kept in the browser's local storage. To show its arrow on video players, the extension checks the address and type of the files loaded by the pages you open and keeps only the video ones in browser memory until the page changes; when you open the list, it reads the beginning of those videos from the same site, without your cookies, to show their resolution; nothing is passed to the app until you choose to download. This detection is on by default and can be turned off in the extension panel. On Facebook and Instagram, opening that list also looks in the page code for other qualities of the same video. While automatic capture is on, the extension notices clicks on magnet links and passes the link to the app; for .torrent files it fetches the file from the site with your existing session and passes only the file, never the cookies. The extension does not read history, passwords or the content of other pages. Only if you click "Conectar conta do YouTube", it reads your YouTube cookies and passes them to the RBDM app on this computer to list and download the formats of your account. They are kept in memory and, during each query or download, in a temporary file that is deleted afterwards. To honor Alt + click, the app checks only the Alt key and the mouse button.

The desktop app connects to the internet only to download the files you request, to download and share the torrents you add (trackers, the public DHT network and other peers can see your IP address and which torrent it is, as with any torrent program; sharing after completion can be turned off in Settings), to read video formats (via yt-dlp, with your YouTube account only if you allowed it), to hand a file to your phone over your local network when you open "Send to phone" (a secret address that stops working when the window closes), to check GitHub releases for updates, and to fetch its video tools from their official sources with SHA-256 verification. No personal data is sent to the developer.

Contact: https://github.com/rsfogaca86/RB-Download-Manager/issues

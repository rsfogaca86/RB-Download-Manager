# Política de privacidade — RB Download Manager

Última atualização: 18 de dezembro de 2026

O RB Download Manager (RBDM) é um aplicativo para Windows com extensões para Microsoft Edge, Google Chrome, Brave, Opera e Firefox. Esta política vale para o aplicativo e para as extensões.

## Resumo

O RBDM não coleta, não vende e não compartilha dados pessoais. Não há conta, anúncios, telemetria nem rastreamento. Tudo o que a extensão vê fica no seu computador.

## O que a extensão usa e para quê

- **Downloads iniciados no navegador:** endereço (URL), nome do arquivo e tamanho. Servem para entregar o download ao aplicativo RBDM, se a captura automática estiver ligada. Downloads menores que o mínimo escolhido ficam no navegador.
- **Link clicado com o botão direito** ("Baixar com RB Download Manager"): o endereço do link vai para o aplicativo.
- **Páginas de vídeo do YouTube:** o identificador e o título do vídeo aberto vão para o aplicativo, para mostrar os formatos disponíveis e baixar o que você escolher. A extensão não lê cookies, histórico, senhas nem o conteúdo de outras páginas.
- **Páginas de filme do Cinema Livre:** o endereço do vídeo, o título e a resolução escolhida vão para o aplicativo quando você clica em baixar. A extensão também lê na página se a sua conta pode ver o filme completo; essa informação não sai da página.
- **Extensão da Chrome Web Store:** não funciona nas páginas do YouTube nem do Cinema Livre e recusa links do YouTube. Os dois itens acima não se aplicam a ela.
- **Preferências** (captura automática e tamanho mínimo) e a última mensagem de status ficam guardadas no armazenamento local do navegador.

Essas informações vão só para o aplicativo RBDM instalado no mesmo computador, pela comunicação local do navegador (Native Messaging). A extensão não envia nada à internet. Para o RBDM saber se ela está instalada e em dia, a ponte grava nesse computador o nome do navegador, a versão da extensão e a hora do último contato.

## Conexões do aplicativo

O aplicativo só se conecta à internet para:

- baixar os arquivos que você pediu, direto dos endereços de origem;
- consultar os formatos públicos de um vídeo e baixá-lo (pelo yt-dlp), sem usar a sua sessão ou os seus cookies;
- verificar se há versão nova do RBDM nas releases do GitHub;
- baixar, na primeira vez, as ferramentas de vídeo (yt-dlp, FFmpeg e Node.js) dos endereços oficiais, conferindo a assinatura SHA-256 de cada arquivo.

Nenhuma dessas conexões envia dados pessoais ao desenvolvedor. Os serviços acessados (GitHub, YouTube e os sites de onde você baixa) seguem as próprias políticas de privacidade.

## Dados no computador

A fila de downloads, as preferências e os registros de atualização ficam em `%LOCALAPPDATA%\RBDM`, na sua conta do Windows. Ao desinstalar, essas pastas podem ser apagadas.

## Contato

Dúvidas e pedidos: abra uma issue em https://github.com/rsfogaca86/RB-Download-Manager/issues.

---

# Privacy policy — RB Download Manager (English)

Last updated: December 18, 2026

RB Download Manager (RBDM) does not collect, sell or share personal data. It has no accounts, ads, telemetry or tracking.

The browser extension only handles the download URL, file name and size of downloads started in the browser, links you choose with "Download with RB Download Manager", the ID and title of the YouTube video you open, and the video address, title and resolution of a Cinema Livre film you choose to download. The Chrome Web Store version does not run on YouTube or Cinema Livre pages and refuses YouTube links. This information goes only to the RBDM desktop app installed on the same computer, through the browser's local Native Messaging channel. The extension sends nothing to the internet. Your preferences are kept in the browser's local storage. The extension does not read cookies, history, passwords or the content of other pages.

The desktop app connects to the internet only to download the files you request, to read public video formats (via yt-dlp, without your session or cookies), to check GitHub releases for updates, and to fetch its video tools from their official sources with SHA-256 verification. No personal data is sent to the developer.

Contact: https://github.com/rsfogaca86/RB-Download-Manager/issues

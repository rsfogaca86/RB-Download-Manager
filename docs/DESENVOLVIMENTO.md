# RB Download Manager — guia detalhado

Gerenciador de downloads para Windows 10 e Windows 11, com interface nativa em português. O RBDM acelera links HTTP/HTTPS dividindo arquivos em segmentos e distribuindo o trabalho entre até 32 conexões por transferência (16 em uma instalação nova). Conexões livres assumem o próximo segmento disponível. O ganho depende da origem e do limite da conexão.

- Consulte a versão em execução abaixo de **Navegadores** na barra lateral ou passe o mouse sobre o ícone do RBDM na bandeja.
- Ao colar uma URL, o aplicativo consulta o servidor, sugere o nome, usa as conexões configuradas e mostra tamanho e suporte a paralelismo. Campos alterados manualmente têm prioridade.
- Para baixar vários arquivos, cole um link por linha em Novo download. A fila valida o lote e elimina links repetidos. Para combinar fontes do mesmo arquivo, use o campo Espelhos.
- Use a barra lateral para combinar estado e tipo de arquivo. Pausar todos e Retomar todos operam sobre a fila completa. O limite de velocidade da fila é agregado e fica salvo entre sessões.
- O aplicativo lembra posição, tamanho e estado normal ou maximizado da janela. Se você sair com a janela minimizada, ela volta no último estado visível. As preferências ficam em `preferences.json` na pasta de dados da conta, separadas de `queue.json`.
- **Fechar (X)** envia o RBDM para a bandeja do Windows e mantém os downloads em andamento. Dê dois cliques no ícone para voltar. Com o botão direito, escolha **Abrir** ou **Sair**. Sair pausa as transferências e salva a fila. Abrir o executável de novo restaura a janela existente.
- A lixeira de uma transferência concluída permite remover somente da lista ou enviar também o arquivo à Lixeira do Windows. Para transferências incompletas, a remoção descarta as partes temporárias.
- Expanda **fontes e conexões** para comparar velocidade atual, média durante conexões ativas, tráfego e falhas. Cada linha numerada acompanha uma conexão lógica que recebe segmentos sucessivos. A barra representa o segmento atual e o tráfego acumula todos os segmentos dessa conexão. Passe o mouse na barra para consultar o intervalo de bytes. As estatísticas cobrem a execução mais recente e incluem novas tentativas. A retomada começa uma nova medição.
- Se o nome personalizado vier sem extensão, o RBDM procura a extensão nos metadados, nos links e nos tipos MIME reconhecidos. Uma extensão explícita tem prioridade.
- De uma a oito transferências simultâneas, três por padrão, com fila persistente, pausa, retomada e histórico.
- Espelhos simultâneos e troca de fonte em novas tentativas. Para combinar espelhos, informe o SHA-256 confiável publicado para o arquivo.
- Se o servidor aceitar menos conexões que o configurado, o download continua com as aceitas, tenta as demais de novo mais tarde e mostra um aviso com o motivo: sem suporte a partes, tamanho não informado, partes incorretas, recusa (com o código HTTP), falta de resposta, arquivo pequeno ou recusa do YouTube.
- Servidores que aceitam partes sem informar ETag forte nem data também são acelerados. Cada parte é conferida pelo intervalo e pelo tamanho total. Ao retomar, o começo do arquivo precisa ser igual ao anterior; se mudou, o download recomeça. Para garantia completa do conteúdo, informe o SHA-256.
- A retomada reutiliza segmentos completos quando o servidor aceita HTTP Range e fornece ETag forte ou data de modificação estável (`Last-Modified` ao menos um minuto anterior à resposta, conferida em cada parte), ou quando há um SHA-256 esperado. No modo de fluxo único, retomar reinicia a transferência.
- Extensões para Chrome, Edge, Firefox e Opera. Use o menu de contexto ou cole o link no painel da extensão. A captura automática começa ativa, sem tamanho mínimo, e respeita as preferências salvas. Ao colar o link na barra de endereços, pressione Enter. Uma captura abre a confirmação com URL, tamanho, progresso e destino. A janela principal pode ficar na bandeja. Para links que abrem uma prévia, use o painel da extensão. A transferência automática exige tamanho conhecido e classificação segura pelo navegador.

## Configurações

Abra **Configurações** na barra lateral. Escolha português do Brasil, inglês ou espanhol para a interface principal do Windows. A extensão, o guia e algumas mensagens de diagnóstico continuam em português. Defina pasta, subpastas, avisos de conclusão, limite de velocidade, compartilhamento de torrents, número de downloads simultâneos e conexões por arquivo. Reduzir a concorrência não interrompe transferências já iniciadas.

O horário diário controla o início de tarefas, inclusive ao cruzar meia-noite. Deixe o RBDM em execução, inclusive na bandeja. Fora do intervalo, os itens ficam aguardando. Trabalhos interrompidos por uma saída completa continuam sujeitos à retomada manual. **Restaurar padrões** só altera as opções após salvar. Opções gerais ficam em `settings.json` na pasta da fila.

Marque **Iniciar com o Windows na bandeja do sistema** e salve para abrir o RBDM no logon, direto na bandeja. A opção vale só para a conta atual. Se mover ou atualizar a pasta do pacote, abra Configurações na nova cópia e salve de novo para atualizar o caminho. A versão instalada faz isso sozinha, ao instalar, atualizar ou abrir, quando a entrada aponta para uma cópia mais antiga ou que não existe mais.

## Confirmar e organizar

O RBDM começa a baixar em uma pasta temporária e aguarda **Confirmar e salvar** antes de entregar o arquivo. É possível trocar a pasta e o nome, preservando a extensão. **Cancelar**, fechar a confirmação ou sair do aplicativo descarta a captura pendente. O navegador pode mostrar a cópia original como cancelada. A extensão preserva esse registro e tenta retomar no navegador se a verificação inicial falhar.

Em Downloads, o aplicativo cria **RBDM Downloads**. PDFs vão para **PDFs**, áudios (MP3, M4A, FLAC, WAV, OGG, Opus etc.) para **Musicas**, demais documentos para **Documentos** e vídeos para **Videos**. Torrents vão para **Torrents**. Os demais formatos, incluindo ZIP e ISO, vão para **Programas**. Uma pasta escolhida manualmente prevalece. Lotes usam a extensão do link.

## Captura e Alt + clique

No Chrome, Edge, Brave e Opera, `downloads.onDeterminingFilename` segura o download antes de **Salvar como**. Se o RBDM aceita, a extensão cancela o download e a janela do navegador não aparece. Se recusa, `suggest()` devolve o download ao navegador. O Firefox não tem esse evento: o download segue até o aceite e então é cancelado. Sites que dependem de login continuam no navegador, porque o RBDM consulta o link sem os cookies deles.

Alt + clique mantém o download no navegador. O pedido automático leva `automatic` e `client`. A ponte confere se o Alt está pressionado e `AltClickWatcher` lembra por 15 segundos um clique com Alt feito naquele navegador, válido para um download. A consulta usa só o estado do Alt e do botão do mouse.

`FrontWindow.Bring` traz a confirmação para frente, e ela fica acima das outras até o primeiro clique ou tecla. A Ajuda (F1) reúne esses atalhos em `HelpDialog`.

Teste nos três navegadores: `node tests/Rbdm.TrayChecks/navegadores.cjs chrome|edge|firefox`, com `playwright-core` no `NODE_PATH` para Chrome e Edge. Usa perfil descartável, ponte simulada e cookies falsos.

## Detecção de vídeos na aba

O botão comum vem de `player-ui.js`, que também cuida de arrastá-lo: o lugar é guardado em `buttonSpot` (`storage.local`) como fração do player, sem registrar site, e a lista abre para o lado com espaço. Após detectar uma fonte, o worker injeta `player.js` no frame correspondente. O menu só pode escolher IDs observados naquela aba e naquele frame. As integrações específicas continuam independentes. No YouTube, a ponte sinaliza `needsSignIn` quando a consulta exige confirmação, e a lista oferece **Conectar conta do YouTube**. A extensão só oferece MP4 direto se os dados do player corresponderem ao vídeo atual e trouxerem áudio e URL completa.

A detecção vem ligada desde a 0.5.29: o acesso aos sites HTTP e HTTPS (página, player incorporado e servidor da mídia) está em `host_permissions`. **Desativar**, em **Vídeos desta aba**, grava `detection: false` em `storage.local`. No Chrome, Edge, Brave e Opera a extensão local recebe o acesso ao instalar e ao se recarregar na versão nova. O Firefox concede na instalação, mas não a quem só atualiza: nesse caso `offerDetection` abre o painel uma vez para a pessoa clicar em **Ativar detecção**. A opção é independente da captura de downloads do navegador. YouTube e Cinema Livre mantêm seus controles próprios.

Em `extensions/shared/background.js`, `webRequest.onResponseStarted` observa respostas GET 200/206. O detector usa o tipo MIME, o caminho e o nome do arquivo. Filtra fragmentos comuns e mantém até 24 fontes distintas por aba em `storage.session`. Navegar, fechar a aba, desligar a detecção ou revogar o acesso remove a lista. O painel omite a consulta da URL na tela. **Baixar** envia à ponte o endereço completo, o nome e, para arquivos diretos, o tamanho total quando conhecido. O RBDM usa a fila e o histórico habituais, sem receber cookies ou cabeçalhos do navegador.

**Qualidade.** A resposta HTTP só traz formato e tamanho. Quando a pessoa abre a lista, `readMedia` usa `extensions/shared/quality.js` para ler a resolução no começo do arquivo (MP4 e WebM/MKV, por `Range`, no máximo 12 trechos) ou no índice (HLS e DASH), sem cookies e com limite de 5 segundos. O resultado fica junto da fonte em `storage.session`, então cada vídeo é lido uma vez. "720p" é o lado menor da imagem, como em `Streams.cs`. Se a leitura falhar, vale a resolução do player em uso ou a escrita no endereço; sem nenhuma delas, a lista mostra "Qualidade não informada". Pedaços de vídeo dividido, que não tocam sozinhos, saem da lista. No Chromium o arquivo entra por `importScripts`; no Firefox, pelo manifesto. Teste sem navegador, com vídeos gerados pelo ffmpeg: `node tests/Rbdm.TrayChecks/qualidade.cjs`.

Com Edge e `playwright-core` disponíveis, rode `node tests/Rbdm.TrayChecks/media.cjs`. O teste usa o manifesto publicado numa cópia temporária, simula a ponte e confere a detecção ligada sem clique e o botão de desligar. A suíte `Rbdm.Checks` verifica a confirmação de MP4 e HLS por MIME com arquivos gerados localmente. `node tests/Rbdm.TrayChecks/deteccao.cjs chrome|edge` parte da extensão da 0.5.28 (tag `v0.5.28`) sem a detecção ativada e confere a instalação nova e a atualização com o navegador aberto.

**Facebook e Instagram.** Os servidores `*.fbcdn.net` e `*.cdninstagram.com` entregam cada faixa em intervalos pelos parâmetros `bytestart` e `byteend`; sem eles, o mesmo endereço assinado devolve a faixa inteira. Imagem e som são faixas separadas com o mesmo `xpv_asset_id`, no parâmetro `efg` (JSON em base64). `metaTrack` agrupa por esse número, `soundOf` acha o som e o pedido leva `audio` junto de `url`. O aplicativo monta um `info.json` com as duas faixas e o yt-dlp junta com o ffmpeg, sem converter. `pageVideos` procura no texto da página as outras qualidades do mesmo vídeo. Na mesma resolução, um arquivo que já traz som tem preferência. Os links expiram em algumas horas. Testes: `node tests/Rbdm.TrayChecks/redes.cjs` (simulado) e `Rbdm.Checks --par URL_IMAGEM URL_SOM` (links reais).

## Torrents

`TorrentService` usa o MonoTorrent 3.0.2. A biblioteca só faz TCP; `PeerTransport` e `UtpSocket` acrescentam uTP (BEP 29), na mesma porta UDP da DHT. Cada fonte é tentada por TCP e, 0,3 s depois, por uTP; fica a primeira que responder. A fila trata o torrent como um download comum, em vagas separadas das HTTP.

- **Entrada:** `magnet.js` captura o clique em magnets; `background.js` baixa o `.torrent` com a sessão do site e manda o conteúdo pela ponte, no limite de 24 MB por mensagem. Também entram por argumento do executável, colagem, lote e arrastar.
- **Dados:** ficam em `.rbdm-{id}/data` e vão para o destino no final. Nomes do torrent passam por validação para nunca sair da pasta. Os arquivos recebem a marca de origem da internet do Windows.
- **Conferência:** o motor roda sem cache de disco (`DiskCacheBytes = 0`), para uma parte só contar como pronta depois de gravada. Ele também guarda a conferência parcial de cada pedaço pelo código do torrent, sem apagá-la ao parar. `ForgetChecks` apaga por reflexão ao soltar, ao começar e na troca para assistir. Ao atualizar o MonoTorrent, `Rbdm.Checks --torrent` acusa se esse campo interno mudou.
- **Assistir:** `MediaServer` serve o arquivo só em `127.0.0.1`, com endereço aleatório, e pede primeiro as partes que o player lê. Trocar a ordem das partes exige parar e retomar o torrent, o que `WatchAsync` faz sozinho.
- **Compartilhar:** `SeedRatio` (padrão 1; 0 desliga; -1 sem fim) e `UploadLimit` (padrão 2 MB/s). Seleção parcial não é compartilhada depois de concluir.
- **Conexões:** a tabela do item mostra cada pessoa conectada. **Procurar mais fontes** consulta rastreadores, DHT e troca de pares na hora.
- **Privados:** o link com a chave do site nunca aparece na lista, em Copiar magnet ou nas mensagens.
- **Windows:** `TorrentHandler` registra o RBDM para `magnet:` e `.torrent` em `HKCU` sem tomar o lugar de outro programa. **Usar o RBDM**, nas configurações, assume. A desinstalação remove só o que é do RBDM.

Testes: `Rbdm.Checks --torrent` (enxame local, sem internet), `node tests/Rbdm.TrayChecks/torrents.cjs` (navegador) e `Rbdm.TrayChecks` (janela, lista, ajustes e registro numa chave descartável).

## Player, celular e itens ocultos

- **Player:** `PlayerWindow` e `PlayerEngine` usam LibVLCSharp com o LibVLC de `libvlc/` (só módulos de leitura; `PlayerSkip`, no csproj, retira codificadores e módulos GPL). Imagens abrem pelo Windows e, se ele não souber (WebP, AVIF, HEIC), pelo FFmpeg do RBDM. A posição de cada mídia fica em `player.json`, com o caminho em hash.
- **Celular:** `PhoneShare` abre uma porta no endereço da rede local só enquanto a janela está aberta, com caminho aleatório de 128 bits, e entrega um único arquivo, com retomada.
- **Ordem da lista:** `CardDrag` move o cartão com o mouse e `DownloadQueue.Move` grava só ao soltar. Esc devolve a ordem. Alt + seta faz o mesmo pelo teclado. A ordem da lista é a ordem em que a fila começa.
- **Ocultos:** `Transfer.Hidden`. O item continua na lista, na busca, nas contagens e nos comandos de todos; o conteúdo do cartão fica borrado (estilo `Veil`) e os botões, nítidos. A barra de progresso também fica nítida até o download terminar (`GaugeVeiled`). O aviso de conclusão do Windows não aparece, porque mostraria o nome.
- **Idioma inicial:** o instalador detecta o do Windows e grava a escolha em `%LOCALAPPDATA%\RBDM\idioma.txt`. Sem `settings.json`, o app usa esse arquivo ou o idioma do Windows; fora de português e espanhol, inglês.
- **Guia:** `docs/LEIA-ME.html` e `docs/guia/`. As telas vêm de `RBDM_RENDER_LOOK` no `Rbdm.TrayChecks`; `RBDM_MEDIA` aponta uma pasta de amostras para testar formatos.

## HLS e DASH

Links `.m3u8` (HLS) e `.mpd` (DASH) são índices de vídeos divididos em partes. Em **Novo download**, o RBDM lê o índice, mostra as resoluções em **Qualidade** e salva um MP4. Vários links colados juntos e links enviados pela extensão usam a melhor resolução. Um manifesto sem extensão no link é reconhecido pelo tipo informado pelo servidor.

O código está em `src/Rbdm.Core/Streams.cs`. O yt-dlp roda só com o extrator `generic` sobre o endereço informado, sem cookies, sessão ou cabeçalhos do navegador, e o FFmpeg monta o MP4. Com faixas de áudio separadas, português tem prioridade. AES-128 comum do HLS funciona; DRM é recusado, assim como transmissões ao vivo. Pausar e retomar aproveita as partes já baixadas. O tamanho é estimado durante o download, e o limite de velocidade da fila HTTP não se aplica. Com SHA-256 informado, o RBDM baixa o próprio arquivo do índice.

Os testes ficam em `tests/Rbdm.Checks/StreamChecks.cs` e geram os vídeos na hora; a parte com servidor local é pulada quando yt-dlp, FFmpeg e Node.js não estão disponíveis (caso do CI). Para um vídeo público: `dotnet run --project tests/Rbdm.Checks -c Release -- --url LINK 360`.

## Cinema Livre

Em `cinemalivre.com.br/filmes/…`, a seta do RBDM sobre o player lista as resoluções que o site oferece (até 720p). O filme é um MP4 direto (SproutVideo) e entra na fila como um download HTTP comum, com conexões paralelas e nome `Título (ano) - 480p.mp4`. O código está em `extensions/shared/cinemalivre.js`. O site interrompe o filme para visitantes e contas grátis (`CL_REDIRECT_APOS_PLAY`); nesses casos a seta só avisa que é preciso entrar ou ter acesso completo. Os links valem por algumas horas: se expirarem, recarregue a página e baixe de novo. Teste: `node tests/Rbdm.TrayChecks/cinemalivre.cjs extensions/chromium-montada`, com `playwright-core` disponível e a pasta contendo `shared` e o manifesto.

## YouTube

Use apenas vídeos que você tem autorização para baixar. Na primeira execução o RBDM baixa sozinho, em segundo plano, o [yt-dlp](https://github.com/yt-dlp/yt-dlp), o FFmpeg ([gyan.dev](https://github.com/GyanD/codexffmpeg)) e o [Node.js](https://nodejs.org/) para `%LOCALAPPDATA%\RBDM\tools`, só para a conta atual. As versões e os SHA-256 ficam fixados em `src/Rbdm.Core/VideoTools.cs`; para atualizar uma ferramenta, troque a URL e o hash ali e publique nova versão. Se o usuário abrir um vídeo antes de terminar, o painel do YouTube mostra o progresso e tenta de novo sozinho. Requer Windows 64 bits.

Clique na seta do RBDM sobre o player. Em **Idioma do áudio**, escolha a faixa e depois a resolução. O RBDM prioriza pt-BR, outras variantes de português e depois a faixa marcada como original. Confira o código do idioma no nome e confirme o destino. O menu mostra estimativas de tamanho. O RBDM combina as faixas originais sem ampliar a imagem. Vídeos com DRM e transmissões ao vivo ficam fora deste fluxo. A disponibilidade depende do YouTube. O limite de velocidade da fila HTTP não controla o processo externo de vídeo.

**Lista imediata.** Ao abrir a seta, `pageFormats` lê do player da página (`getPlayerResponse`, no contexto da página) as resoluções, os idiomas e os tamanhos, sem conta e sem o yt-dlp. Cada resolução mostra o tamanho do maior codificador, porque quem escolhe é o player. A consulta `formats`, pelo yt-dlp, só acontece com a conta conectada, para acrescentar os formatos Premium.

**Conta e Premium.** Sem autorização, a consulta é anônima e a conta aparece como opção no rodapé da lista. **Conectar conta do YouTube** abre o painel da extensão, que pede a permissão opcional `cookies` e o acesso a `*.youtube.com` (no Firefox, também o consentimento de dados de autenticação). `background.js` lê os cookies do YouTube da aba a cada pedido e os envia à ponte em `session`. `YouTubeSession.From` aceita só cookies de `youtube.com` de uma conta conectada. A sessão fica na memória do aplicativo. O yt-dlp só lê cookies de arquivo, então cada execução usa uma cópia em `%LOCALAPPDATA%\RBDM\sessao`, apagada quando o processo termina. Se a consulta com a conta falhar, o RBDM tenta sem ela. Formatos marcados como Premium pelo yt-dlp só entram na lista com a conta, como opção separada. Playlists usam o formato comum quando os dois existem. Depois de reabrir o aplicativo, a sessão volta no próximo pedido feito pelo navegador.

**Conta em janela anônima.** Em janela anônima sem login, `youtubeAccount` informa `available` quando a janela normal tem conta e só a usa (`borrowed`) depois do clique em **Usar a conta da janela normal**, guardado em `storage.session`.

**Download pelo player invisível.** Vale para toda resolução comum, sem conta e sem yt-dlp. `capturePlayer` (`background.js`) roda na página depois da escolha, abre a mesma página do vídeo num `iframe` fora da tela e sempre mudo, e copia o que o player do YouTube entrega ali ao `SourceBuffer`. O player anda em velocidade normal e pula para onde termina o que já chegou, então o tempo não depende da duração. O vídeo da tela não é tocado. Não há pedido próprio ao YouTube, alteração dos pedidos dele nem identidade falsa: se o player for recusado, o RBDM avisa e para.

- **Precisão:** cada trecho (`moof`+`mdat` no MP4, `Cluster` no WebM) é lido pelo tempo. Repetido é descartado, salto volta ao ponto que falta, e resolução diferente da pedida recarrega o player a partir dali. O anúncio toca até o fim e fica de fora, porque a duração da fonte é outra. No RBDM, `PlayerCapture.CheckAsync` lê as duas faixas inteiras antes de entregar: altura, início no zero, sem buracos nem repetições.
- **Ritmo:** o player do YouTube faz no máximo 20 pedidos a cada 10 segundos (medido em 23/12/2026) e espera a janela virar. Saltar cedo demais cancela pedidos e gasta essa cota, por isso o salto espera 0,7 s e um trecho novo. O limite vale por player: vídeos acima de 3 minutos são divididos entre dois ou três players (`split` em `youtube.js`; um só quando outro download corre na mesma aba, dois em computadores com até 4 GB). Cada um recebe a sua parte, e o seguinte só aceita o começo depois de ver o trecho que pertence ao anterior. Se um falhar, demorar ou vier em outro formato, o vizinho assume. O tamanho exato do som confirma o conjunto; se não bater, o vídeo recomeça com um player só.
- **Fluxo:** `captured` cria o item logo no começo, com tamanhos estimados. `youtube.js` envia partes de até 6 MB, ou o que houver a cada 0,6 s, à ponte (`capturePart`). A ponte fica aberta durante o vídeo (`deliver` em `background.js`) e grava as faixas `video`, `video1`, `video2` e o som correspondente em `%LOCALAPPDATA%\RBDM\captura`; o player espera quando há mais de 48 MB sem gravar. `captureDone` confere os tamanhos, `captureReset` recomeça, `captureWait` avisa que a página continua aberta e `captureDrop` interrompe. `PlayerCapture` acompanha a pasta, mostra o progresso e junta as faixas sem converter, lendo as partes em sequência (`concat:` do FFmpeg): WebM para VP9 ou AV1 com Opus, MP4 para AAC, MKV no resto.
- **Andamento:** o tamanho mostrado inclui o que o player já recebeu do trecho em curso (`captureWait` com o total, no máximo a cada 250 ms), mas só partes gravadas contam para concluir. A velocidade é a média dos últimos 3 s (`SpeedWindow`).
- **Troca de versão:** ao abrir a lista, a extensão compara a própria versão com a da pasta e troca antes de baixar; a lista reabre sozinha. Nunca troca com um download em andamento.
- **Limites:** a aba precisa ficar aberta. O navegador só inicia um player em aba visível; depois disso ela pode ir para trás. Com a aba escondida os temporizadores da página rodam uma vez por minuto, então `captureTick` marca o ritmo a partir do `background.js`. Cancelar no RBDM ou na página encerra os dois lados. Sobras com mais de um dia são apagadas ao abrir o RBDM.
- **Teste:** `node tests/Rbdm.TrayChecks/captura.cjs chrome|edge`, com um player simulado que erra de propósito: anúncios, idioma e formato trocados, trechos perdidos, vídeo dividido entre três players, um deles preso, e a ponte antiga.

**Janelas anônimas.** O manifesto Chromium usa `"incognito": "spanning"`: um só `background.js` atende as janelas normais e anônimas. A liberação é da pessoa, por navegador e perfil. Em **Navegadores**, **Liberar** grava o pedido `private` e abre `controle.html`, que leva à página da extensão no navegador. O RBDM lê a situação no perfil (`incognito` em Secure Preferences; `internal:privateBrowsingAllowed` no Firefox). Depois de instalar ou atualizar sem a liberação, a extensão abre `liberar.html` uma vez por perfil. Ligar a opção recarrega a extensão, que põe a seta nas abas do YouTube já abertas, inclusive anônimas. Teste: `node tests/Rbdm.TrayChecks/navegadores.cjs chrome|edge|firefox --anonima`.

**Playlist inteira.** Há dois caminhos. No YouTube, abra um vídeo que esteja tocando dentro de uma playlist (endereço com `list=`), clique na seta do RBDM e escolha **Baixar a playlist inteira**. Ou cole o link da playlist (`youtube.com/playlist?list=…` ou `watch?v=…&list=…`) em **Novo download**. O RBDM lê a playlist pelo yt-dlp (`--flat-playlist`) e lista até 500 vídeos, todos marcados; vídeos privados ou removidos ficam de fora. Escolha os vídeos, a qualidade (**Melhor disponível** ou até 1080p, 720p, 480p ou 360p, pelo lado menor do vídeo) e a pasta, que por padrão é `Videos\<nome da playlist>`. Cada vídeo entra na fila como um download comum, na ordem da playlist e com o número na frente do nome (`001 - Título.mp4`). O formato exato é escolhido na hora de baixar cada vídeo (`VideoSelection.Auto` e `YouTube.PickAuto`): a maior resolução até o limite, preferindo MP4, ou a menor se nenhuma couber. Aí o nome ganha a resolução e a extensão reais (`001 - Título - 720p.mp4`). O áudio segue a mesma prioridade do vídeo avulso. A página `youtube.com/playlist` em si não mostra a seta do RBDM; use um vídeo da playlist ou cole o link. Playlists privadas, Assistir mais tarde e Vídeos curtidos dependem da conta autorizada.

Em tela cheia, o RBDM oculta a seta e fecha o menu, em todos os sites. Quando a página põe em tela cheia um player de outro endereço, o quadro não é avisado pelo navegador: `magnet.js` percebe na página e `background.js` avisa os quadros da aba. Teste: `node tests/Rbdm.TrayChecks/telacheia.cjs chrome|edge`. Ao sair, a seta reaparece. O menu acompanha trocas de vídeo e Shorts sem recarregar a página. A confirmação do vídeo permanece à frente até o primeiro clique, toque ou comando do teclado na janela. O RBDM tenta baixar áudio e vídeo em paralelo e divide as conexões configuradas entre as faixas, um quarto para o áudio, quando o formato permite. Se a tentativa falhar, repete pelo modo tradicional mantendo a seleção. A velocidade depende do servidor e da conexão.

## Usar o pacote

1. Extraia o ZIP completo em uma pasta que você pretende manter.
2. Abra `RBDM.exe` na raiz. O pacote universal escolhe x86 ou x64 automaticamente. Se tiver escolhido gerar o pacote dependente do runtime, instale o [.NET Desktop Runtime 10 para Windows](https://dotnet.microsoft.com/download/dotnet/10.0) na mesma arquitetura.
3. Para integrar os navegadores, selecione **Navegadores** e clique em **Instalar em todos**. O RBDM registra a ponte, detecta Chrome, Edge, Brave, Opera e Firefox e abre em cada um uma página com o passo a passo e botões de copiar. Quando a extensão é carregada, ele percebe sozinho e passa para o próximo. A extensão fica em `%LOCALAPPDATA%\RBDM\extensao`, é atualizada junto com o aplicativo e se recarrega sozinha no navegador. O modo desenvolvedor e o clique em Carregar sem compactação continuam necessários uma vez por navegador, porque a extensão não está nas lojas; deixe o modo desenvolvedor ligado. No Firefox, basta confirmar a extensão assinada pela Mozilla.

O pacote usa URLs diretas HTTP/HTTPS. Links que dependem de cookies, tokens de sessão ou cabeçalhos específicos do navegador podem exigir que o download continue pelo próprio navegador. URLs `blob:` e DRM não são tratados. O RBDM guarda a fila no perfil local do usuário, inclusive os links inseridos. Remova a entrada do histórico se o link for temporário ou sensível. Para armazenar a fila em outra pasta, defina `RBDM_DATA_DIR` antes de abrir o aplicativo. Para escolher outra raiz para a pasta RBDM Downloads, defina um caminho absoluto em `RBDM_DOWNLOAD_DIR`.

## Atualizações automáticas

O RBDM consulta as releases do repositório no GitHub 20 segundos depois de abrir e a cada hora. Quando há versão nova, a barra lateral mostra **Nova versão disponível** e a bandeja exibe um aviso. **Atualizar agora** baixa o arquivo da release e confere o SHA-256 que o GitHub calcula para cada arquivo (campo `digest`; releases antigas usavam um `.sha256` anexado), pausa e salva a fila e reabre o aplicativo já atualizado. Na instalação feita pelo instalador, roda o novo `RBDM-Setup` em modo silencioso. A versão portátil não é mais publicada: uma cópia portátil antiga avisa e abre a página da versão. Aplicativos até a 0.5.23 ignoram releases sem um arquivo `*-win-x86-x64-autonomo.zip`, e até a 0.5.9 também sem os `.sha256`. Por isso toda release leva um ZIP de compatibilidade (`scripts/compatibilidade.ps1`), que só contém um aviso em texto: a cópia instalada enxerga a versão e baixa o `RBDM-Setup`. Uma cópia portátil antiga avisa da versão nova, mas precisa instalar pelo `RBDM-Setup`. Downloads pausados pela atualização podem ser retomados em seguida. Se a pasta exigir permissão de administrador, o Windows pede a confirmação. O registro da última troca fica em `%LOCALAPPDATA%\RBDM\updates\atualizacao.log`. As extensões sobem sempre com a mesma versão do aplicativo. Ao abrir, o RBDM copia a extensão nova para `%LOCALAPPDATA%\RBDM\extensao`. Cada arquivo é gravado por cópia temporária e troca, com novas tentativas; um arquivo em uso não bloqueia os outros, e o `manifest.json` só muda quando todos entraram. Se algo falhar, o RBDM tenta de novo por até uma hora; o resultado fica em `sincronizacao.log` na mesma pasta. O XPI do Firefox leva a versão no nome (`rbdm-firefox-X.Y.Z.xpi`), porque o Firefox prende o arquivo que instalou. No Chromium, a extensão se recarrega quando a ponte informa a versão nova e ela já está na pasta. No Firefox, a assinada se atualiza pelo canal `extensao-firefox`.

O RBDM também confere o que cada navegador usa de fato: no Chromium, a pasta registrada no perfil (`Secure Preferences`); no Firefox, a versão em `extensions.json`. Se a extensão foi carregada de outra pasta ou está em versão anterior, a bandeja avisa e, em **Navegadores**, o botão vira **Atualizar**: no Firefox abre o XPI novo para confirmar e no Chromium guia a troca pela pasta fixa, que só precisa ser feita uma vez.

## Publicar uma nova versão

1. Faça o commit das alterações.
2. Execute `.\scripts\nova-versao.ps1 -Versao 0.5.1 -Notas "Resumo das mudanças"`. O script põe a mesma versão no aplicativo e nas duas extensões (sempre, para o navegador nunca ficar com a extensão antiga), compila, roda os testes, cria o commit e a tag `v0.5.1` e envia ao GitHub.
3. O workflow **Release** recusa a tag se alguma extensão estiver com versão diferente do aplicativo, assina a extensão do Firefox na Mozilla (obrigatório), gera o pacote universal e o instalador (Inno Setup, `installer/rbdm.iss`) e publica a release com `RBDM-Setup-X.Y.Z.exe`, o ZIP de compatibilidade e os `.sha256` dos dois. Os arquivos **Source code** são gerados pelo GitHub em toda release e não podem ser removidos; não são necessários para usar o RBDM.
4. O XPI assinado e o `firefox-updates.json` vão para a release fixa `extensao-firefox` (pré-lançamento, fora da lista de versões), que o `update_url` do manifesto do Firefox consulta.

O repositório usado pelo atualizador fica em `RbdmRepository`, no `Directory.Build.props`.

## Integração com os navegadores

Desde a 0.5.18 a extensão não é distribuída por lojas. No Chrome, Edge, Brave e Opera ela é carregada uma vez da pasta fixa `%LOCALAPPDATA%\RBDM\extensao\chromium`; no Firefox vai o XPI assinado pela Mozilla (canal não listado). Os IDs antigos das lojas continuam em `Directory.Build.props` só para a ponte aceitar e Navegadores reconhecer e trocar essas instalações.

- **Limite dos navegadores:** no Windows sem domínio, Chrome e Edge só instalam sozinhos extensões das próprias lojas, mesmo com administrador. Por isso a primeira carga é manual e o Modo do desenvolvedor precisa ficar ligado; sem ele o navegador desativa a extensão (`disable_reasons` com `1 << 24`).
- **Detectar:** `BrowserSetup.Inspect` lê o registro da extensão em cada perfil (o navegador deixa `{}` depois de remover, o que conta como não instalada) e o combina com o último contato dela, gravado pela ponte em `%LOCALAPPDATA%\RBDM\integration` (`BrowserLink`).
- **Atualizar:** o RBDM copia a versão nova para a pasta fixa ao abrir, com o manifesto por último. A cada minuto (`alarms`) a extensão compara a versão do disco com a que está em uso, se recarrega e troca a seta nas abas do YouTube já abertas. Nenhum clique é necessário. O botão Atualizar abre `controle.html` da própria extensão, que faz isso na hora. No Firefox quem atualiza é o navegador, pelo `update_url`, em até um dia; não há como a extensão antecipar.
- **Remover:** o aplicativo grava um pedido que vale 60 segundos e abre `controle.html`; a extensão recolhe o pedido e se remove. Se não responder em 25 segundos, Navegadores mostra os passos manuais.

## Compilar e validar

Execute os comandos em PowerShell no Windows com o SDK .NET 10.

```powershell
dotnet build RBDM.sln -c Release
dotnet run --project tests/Rbdm.Checks -c Release
.\scripts\publicar.ps1
```

A suíte aceita `--torrent`, `--videos` e `--resto`, três partes independentes que podem rodar ao mesmo tempo. Sem argumento, roda inteira.

Para testar a bandeja no Windows, primeiro escolha **Sair** no RBDM. Execute `dotnet run --project tests/Rbdm.TrayChecks -c Release`. Para incluir o teste de segunda abertura, acrescente `-- dist/RBDM-0.5.0-win-x86-x64-autonomo/RBDM.exe`. Para testar também o Edge com perfil temporário, registre o pacote x64, disponibilize o módulo Node.js `playwright-core` e acrescente `--edge` após o caminho do executável. A opção adicional `--video` testa um vídeo aberto da Blender Foundation e verifica resolução e áudio com FFprobe.

O script gera um único ZIP x86 e x64 em `dist/Entrega/`. Aceita `-Architecture win-x64|win-x86|win-arm64` e `-FrameworkDependent` para usar o runtime instalado no Windows. A configuração padrão gera o pacote autônomo universal para Windows de 32 e 64 bits.

As extensões usam a ponte Native Messaging e um named pipe restrito à conta do Windows. O guia inclui instruções de instalação local e referências oficiais. [Chrome Native Messaging](https://developer.chrome.com/docs/extensions/develop/concepts/native-messaging) · [Microsoft Edge Native Messaging](https://learn.microsoft.com/en-us/microsoft-edge/extensions/developer-guide/native-messaging) · [Mozilla Native Manifests](https://developer.mozilla.org/en-US/docs/Mozilla/Add-ons/WebExtensions/Native_manifests) · [Opera Testing and Debugging](https://help.opera.com/en/extensions/testing/)

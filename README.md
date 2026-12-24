# RB Download Manager

Gerenciador de downloads para Windows 10 e 11. Acelera downloads dividindo o arquivo em partes baixadas ao mesmo tempo e se integra ao navegador.

## Funções

- Até 32 conexões em paralelo por arquivo, com pausa, retomada e aviso do motivo quando o servidor aceita menos
- Torrents por link magnet ou arquivo `.torrent`, com escolha dos arquivos, opção de assistir enquanto baixa e sem anúncios
- Player próprio para vídeo, áudio e imagem, direto da lista, com os codecs incluídos
- Envio do arquivo pronto para o celular por QR Code, pelo Wi-Fi, sem passar pela internet
- Ocultar com desfoque um item ou a lista inteira
- Tema claro, escuro ou igual ao Windows
- Fila com vários downloads simultâneos, limite de velocidade e horário agendado
- Captura automática de downloads no Chrome, Edge, Firefox e Opera
- Funciona também em janelas anônimas e privativas, depois que você libera a extensão nelas
- Alt + clique num link para baixar pelo navegador, sem o RBDM
- Detecção automática de vídeos diretos, HLS e DASH na aba, com resolução, duração e tamanho, inclusive em players incorporados
- Download de vídeos do YouTube com escolha de resolução e idioma do áudio, e formatos Premium para assinantes
- Download de vídeos em HLS (`.m3u8`) e DASH (`.mpd`), salvos em MP4
- Vídeos do Facebook e do Instagram com imagem e som juntos num só MP4
- Download de filmes do Cinema Livre, para contas com acesso ao filme completo
- Organização automática em pastas (Documentos, PDFs, Músicas, Vídeos, Programas, Torrents)
- Verificação de integridade por SHA-256
- Funciona na bandeja do sistema e pode iniciar com o Windows
- Interface em português, inglês e espanhol, começando no idioma do Windows
- Atualização automática com um clique

## Vídeos desta aba

A detecção já vem ativada. Reproduza o vídeo e clique no botão do RBDM sobre o player (arraste-o se ele estiver atrapalhando) ou escolha **Baixar** em **Vídeos desta aba**. Confirme o destino no RBDM. A lista vem da melhor qualidade para a pior e avisa quando a opção é só áudio ou não tem áudio. Se houver vários links HLS, prefira a opção com "melhor de".

## Torrents

Clique num link magnet ou num arquivo `.torrent` no navegador, cole o magnet em **Novo download** ou arraste o arquivo para a janela. O RBDM mostra o conteúdo e você marca o que quer baixar. Na lista, esses downloads têm a etiqueta **Torrent**, e **Copiar magnet** copia o link para compartilhar. **Assistir** abre o vídeo antes de terminar. As conexões abertas aparecem uma a uma, e **Procurar mais fontes**, no botão direito, busca outras na hora.

Quem baixa um torrent também envia partes a outras pessoas, e o seu endereço IP fica visível para elas. Por padrão, o RBDM compartilha até enviar o tamanho do que baixou, a no máximo 2 MB/s. Use a chave **Compartilhando** em cada torrent concluído, ou mude o padrão em **Configurações > Torrents**. Torrents privados não oferecem Copiar magnet, para não expor a sua chave do site. As conexões usam TCP; o protocolo uTP ainda não é aceito.

Para abrir magnets de qualquer programa com o RBDM, clique em **Usar o RBDM** nas configurações.

## Conta do YouTube

As resoluções, os idiomas e o download funcionam sem conta. Conectar a conta é opcional: na lista, clique em **Conectar conta do YouTube** e aceite a permissão para ver também os formatos Premium da sua assinatura. A conta só é necessária para Premium. O vídeo chega pelo próprio navegador, em players invisíveis e sem som (até três nos vídeos longos, para aproveitar a internet), e o item aparece na lista do RBDM com o progresso. Você pode continuar assistindo ou abrir outro vídeo; só não feche a aba até terminar. Os cookies do YouTube vão só para o RBDM no mesmo computador e não ficam na fila nem no histórico. Para retirar o acesso, clique em **Desconectar conta** no painel da extensão.

Use vídeos que você tem autorização para baixar. O RBDM precisa de um arquivo ou manifesto HTTP(S) acessível sem a sessão do navegador. DRM, transmissões ao vivo e players que só expõem fragmentos podem impedir o download.

## Player, celular e privacidade

Dê dois cliques num vídeo, áudio ou imagem da lista para abrir. Para mandar ao celular, clique com o botão direito, escolha **Enviar para o celular…** e aponte a câmera para o código. Os dois aparelhos precisam estar no mesmo Wi-Fi.

Arraste um download com o mouse para mudar a ordem da lista (ou Alt + seta para cima ou para baixo). A fila começa por quem está mais acima.

**Ocultar todos** (Ctrl + H) borra os itens, que continuam na lista. Para um só, clique nele com o botão direito e escolha **Ocultar item**; em torrents, a opção também está no menu de três pontos. Enquanto o download não termina, a barra de progresso continua visível. Não é uma senha: os arquivos continuam na pasta e quem usa o computador pode mostrá-los de novo.

## Baixar

Acesse [Releases](https://github.com/rsfogaca86/RB-Download-Manager/releases/latest) e baixe:

- **RBDM-Setup-X.Y.Z.exe**: instalador para Windows 10 e 11

Quando sair uma versão nova, o RBDM avisa e basta clicar em **Atualizar agora**.

## Licenças de terceiros

Torrents usam [MonoTorrent](https://github.com/alanmcgovern/monotorrent), Mono.Nat e ReusableTasks, sob a licença MIT. O QR Code usa [QRCoder](https://github.com/Shane32/QRCoder) (MIT). O player usa [LibVLC](https://www.videolan.org/vlc/libvlc.html) e LibVLCSharp, da VideoLAN, sob a LGPL 2.1 ou posterior, sem modificações e em arquivos separados. Textos e código-fonte em [docs/TERCEIROS.txt](docs/TERCEIROS.txt).

## Desenvolvimento

Requer o SDK .NET 10. Para publicar uma versão: `.\scripts\nova-versao.ps1 -Versao X.Y.Z -Notas "o que mudou"`. Detalhes em [docs/DESENVOLVIMENTO.md](docs/DESENVOLVIMENTO.md).

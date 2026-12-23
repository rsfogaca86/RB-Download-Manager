# Gerenciadores de download para Windows

Pesquisa de 17/12/2026. A comparação usa materiais dos projetos e considera os fluxos de transferência HTTP/HTTPS do RBDM. As medições de desempenho foram feitas apenas no RBDM em servidor local.

## Conexões e integridade

O IDM apresenta detalhes e progresso por segmento. O aria2 permite configurar a divisão por tamanho e o número de conexões, além de verificar o arquivo. O Persepolis também documenta múltiplos segmentos. O RBDM 0.3.0 mostra a origem, o intervalo em bytes, o progresso do segmento, a velocidade instantânea, a média e o tráfego acumulado por conexão lógica. O número de linhas depende das conexões efetivamente usadas. Cada trabalhador assume o próximo segmento livre. [IDM](https://google.internetdownloadmanager.com/support/using_idm/using_idm.html) · [aria2](https://aria2.github.io/manual/en/html/aria2c.html) · [Persepolis](https://github.com/persepolisdm/persepolis)

## Organização e consumo de rede

Free Download Manager e AB Download Manager oferecem controle de tráfego. Motrix organiza tarefas, e o Ant Download Manager descreve filas e modos de transferência. O RBDM ganhou limite de velocidade compartilhado, controles para pausar e retomar a fila e filtros combináveis por estado e tipo. A remoção de uma transferência concluída oferece escolhas separadas para histórico e arquivo. [FDM](https://www.freedownloadmanager.org/features.htm) · [AB Download Manager](https://abdownloadmanager.com/) · [Motrix](https://motrix.app/) · [AntDM](https://antdownloadmanager.com/downloads/help/antDM_en.pdf#page=61)

## Entrada em lote

JDownloader tem o LinkGrabber e DownThemAll permite filtrar itens antes da transferência. No RBDM, o campo principal recebe um link por linha, valida o lote e descarta repetições. O campo Espelhos continua reservado para URLs do mesmo arquivo com SHA-256 conhecido. [JDownloader](https://support.jdownloader.org/en/knowledgebase/article/linkgrabber-how-to-add-links) · [DownThemAll](https://www.downthemall.org/howto/help/german-menu/fenster-downloads-auswahlen/)

## Integração

XDM, Neat Download Manager, Gopeed e ArrowDL documentam integração com navegadores. O RBDM usa uma extensão local e uma ponte Native Messaging. A nova versão orienta o registro, permite ajustar o tamanho mínimo e faz novas consultas quando o navegador ainda está determinando os dados do arquivo. A extensão solicita a retomada pelo navegador se a verificação inicial falhar. [XDM](https://github.com/subhra74/xdm) · [Neat](https://www.neatdownloadmanager.com/index.php/en/about) · [Gopeed](https://github.com/GopeedLab/browser-extension/) · [ArrowDL](https://github.com/setvisible/ArrowDL)

## Limites

O recorte cobre 13 produtos. Distribuição pelas lojas, captura de streaming, torrents (incluídos na 0.6.0) e sincronização de credenciais ficam fora desta versão. A velocidade depende do servidor e das condições de rede.

## Atualização 0.5.0

O recorte anterior abrange 13 produtos. A revisão priorizou tarefas diárias no Windows. Não houve teste de desempenho lado a lado.

| Referência | Recurso observado | Situação no RBDM |
|---|---|---|
| [IDM](https://www.internetdownloadmanager.com/support/using_idm/options.html) | Conexão, pastas, integração, proxy e opções gerais | Configuração de pasta, conexões, captura no navegador e preferências locais. Proxy manual e logins de sites permanecem ausentes. |
| [Free Download Manager](https://www.freedownloadmanager.org/features.htm) | Idiomas, agenda, tráfego e transferência remota | Três idiomas para a interface principal, início diário por horário e limite HTTP. Controle remoto e conversão permanecem ausentes. BitTorrent entrou na 0.6.0. |
| [Gopeed](https://github.com/GopeedLab/gopeed/releases) | Classificação automática e verificação HTTP | Pastas por categoria com opção de desligar e verificação por SHA-256. Sem regras personalizadas por extensão. |
| [aria2](https://aria2.github.io/manual/en/html/aria2c.html) | Concorrência de tarefas e divisão de arquivos | Uma a oito tarefas e até 32 conexões por transferência HTTP elegível. Sem Metalink ou RPC. |

JDownloader e DownThemAll continuam referências para seleção de links em lote. Uma prévia seletiva de lotes, importação de listas e captura de sites completos não fazem parte deste pacote. A tradução cobre o fluxo principal do aplicativo Windows. Diagnósticos técnicos, extensão e documentação ainda têm textos em português.

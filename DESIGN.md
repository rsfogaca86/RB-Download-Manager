# RBDM · Relojoaria azul

Modo: Operate. A pessoa alterna entre o navegador e a fila, muitas vezes por segundos. A leitura do progresso vem primeiro.

## Ideia

Um relógio de precisão em azul. O progresso é uma régua de cem traços com um ponteiro de latão, e o player usa um mostrador redondo. A barra lateral azul-noite é igual nos dois temas. Verde aparece só na chave ligada, que quer dizer "compartilhando" ou "ativo".

## Marca

Nuvem de porcelana azul com seta de latão, modelada em 3D (three.js, cena feita para o projeto). O usuário escolheu entre 15 opções.

| Arquivo | Uso |
|---|---|
| `src/Rbdm.Desktop/Rbdm.ico` | Executável, barra de tarefas e bandeja. Até 40 px usa um desenho próprio, com seta maior e nuvem mais escura |
| `src/Rbdm.Desktop/LogoCloud.png`, `LogoArrow.png` | Marca dentro do app, em camadas, para a seta se mover |
| `extensions/shared/icon.png` | Extensão e páginas da extensão |
| `installer/lateral-*.png`, `logo.png` | Assistente de instalação |
| `docs/guia/logo.png` | Guia |

Sobre vídeos, a extensão desenha a marca em SVG em `player-ui.js`, para não expor arquivos aos sites.

## Cores

As fontes da verdade são `Themes/Light.xaml` e `Themes/Dark.xaml`. `popup.css`, `player-ui.js` e `docs/LEIA-ME.html` repetem os mesmos valores.

| Papel | Claro | Escuro |
|---|---|---|
| Canvas | #E9EDF4 | #0A1122 |
| Surface | #FCFDFE | #121C33 |
| Ink / Muted | #0F1B33 / #4F5D78 | #ECF1FB / #9DACC9 |
| Accent | #1D4ED0 azul | #DDBF76 latão |
| Bad | #A82B33 | #FF9A97 |
| Share | #1B7A4B | #5FD19A |
| Rail | #0A1A3A | #081430 |

Texto sempre com contraste mínimo de 4,5:1. Botão neutro sobre rodapé usa Track, não Soft.

## Tipografia

Segoe UI Variable, com Segoe UI de reserva, e algarismos tabulares. A porcentagem é o maior número do item.

## Luz e profundidade

- Cartões têm folha com degradê sutil, borda de luz e sombra deslocada. A sombra fica em uma peça própria, com cache, e o texto fica fora dela para continuar nítido.
- O botão principal tem brilho no topo e sombra da própria cor. Há um por tela.
- O fundo tem uma aura fraca no canto superior direito.

## Movimento

| Momento | O que acontece |
|---|---|
| Baixando | Uma luz percorre os traços já baixados e a seta do logo desce e volta |
| Terminou | A luz cruza a régua inteira uma última vez |
| Mouse sobre um item | Uma luz acompanha o mouse, com anel e sombra mais forte. O item não sai do lugar |
| Clique | O botão cede 2,5% |
| Janela ou item novo | Entra em 220 a 320 ms, já legível |
| Troca de tema | Um retrato do tema anterior se desfaz em 260 ms |

Tudo respeita a opção do Windows que desliga animações e `prefers-reduced-motion`. As animações contínuas param quando a janela vai para a bandeja e rodam a 20 quadros por segundo.

## Reproduzir e tamanhos

- **Na lista:** um disco com triângulo cheio e aro de 48 traços ocupa o lugar da porcentagem nos itens que tocam. Em torrent baixando, o aro mostra o andamento e a porcentagem vai para junto do tamanho. Em imagens, o símbolo é uma foto.
- **No player:** o disco de latão fica sempre no centro da barra e é o único botão cheio. A barra de tempo mostra o momento sob o mouse. Em tela cheia, a barra vira um painel de até 1180 px, com cantos de 16 px.
- **Largura:** nada encolhe até espremer. Abaixo de 820 px de lista, o nome ganha a linha inteira e a régua desce; em concluídos, a régua sai e o tamanho sobe para a linha do estado. No player, saem nesta ordem: nome (já está no título), velocidade e faixas (vão para Mais opções), saltos de 10 s e régua de volume.
- **Altura:** o mostrador de áudio cresce com a janela e, em janela baixa, fica ao lado do nome.

## Não fazer

Texto com degradê, vidro decorativo, brilho sem deslocamento, faixa colorida na lateral de cartões, título pequeno acima do título, ícone de seta com degradê.

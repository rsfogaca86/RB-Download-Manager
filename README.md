# RB Download Manager

Gerenciador de downloads para Windows 10 e 11. Acelera downloads dividindo o arquivo em partes baixadas ao mesmo tempo e se integra ao navegador.

## Funções

- Até 16 conexões em paralelo por arquivo, com pausa e retomada
- Fila com vários downloads simultâneos, limite de velocidade e horário agendado
- Captura automática de downloads no Chrome, Edge, Firefox e Opera
- Download de vídeos do YouTube com escolha de resolução e idioma do áudio
- Download de vídeos em HLS (`.m3u8`) e DASH (`.mpd`), salvos em MP4
- Download de filmes do Cinema Livre, para contas com acesso ao filme completo
- Organização automática em pastas (Documentos, PDFs, Músicas, Vídeos, Programas)
- Verificação de integridade por SHA-256
- Funciona na bandeja do sistema e pode iniciar com o Windows
- Interface em português, inglês e espanhol
- Atualização automática com um clique

## Baixar

Acesse [Releases](https://github.com/rsfogaca86/RB-Download-Manager/releases/latest) e baixe:

- **RBDM-Setup-X.Y.Z.exe**: instalador (recomendado)
- **RBDM-X.Y.Z-win-x86-x64-autonomo.zip**: versão portátil

Quando sair uma versão nova, o RBDM avisa e basta clicar em **Atualizar agora**.

## Desenvolvimento

Requer o SDK .NET 10. Para publicar uma versão: `.\scripts\nova-versao.ps1 -Versao X.Y.Z -Notas "o que mudou"`. Detalhes em [docs/DESENVOLVIMENTO.md](docs/DESENVOLVIMENTO.md).

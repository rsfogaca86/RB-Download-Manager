using System.ComponentModel;
using Rbdm.Core;

namespace Rbdm.Desktop;

public sealed class TransferRow(Transfer entry) : INotifyPropertyChanged
{
    private SpeedWindow[] rates = [];
    private bool expanded;
    public bool Expanded
    {
        get => expanded;
        set { expanded = value; UpdatePeers(); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); }
    }
    /// <summary>Aviso de que o download usa menos conexões que o configurado, com o motivo.</summary>
    public string NoticeText => Entry.Notice is not { } notice ? "" :
        string.Format(Ui.T("Usando {0} de {1} conexões."), notice.Used, notice.Wanted) + " " + string.Format(Ui.T(notice.Reason switch
        {
            ConnectionLimit.NoRanges => "O servidor não permite dividir este arquivo.",
            ConnectionLimit.UnknownSize => "O servidor não informou o tamanho do arquivo.",
            ConnectionLimit.WrongParts => "O servidor não entregou corretamente as partes pedidas.",
            ConnectionLimit.Refused => "O servidor recusou as demais (HTTP {0}).",
            ConnectionLimit.Dropped => "O servidor não respondeu às demais ou as encerrou.",
            ConnectionLimit.SmallFile => "O arquivo é pequeno demais para dividir mais.",
            _ => "O YouTube não aceitou o download em partes."
        }), notice.Status);
    public System.Windows.Visibility NoticeVisibility => Entry.Notice is not null && (Expanded || Entry.State != TransferState.Completed)
        ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public bool IsTorrent => Entry.IsTorrent;
    private static System.Windows.Visibility Show(bool on) => on ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility TorrentVisibility => Show(IsTorrent);
    /// <summary>Há vídeo ou música entre os arquivos escolhidos. Nulo enquanto a lista de arquivos não chega.</summary>
    public bool? HasMedia { get; set; }
    private MediaKind? playable;
    /// <summary>O que há para reproduzir no download concluído. Nulo até o Dashboard olhar o disco, fora da interface.</summary>
    public MediaKind? Playable
    {
        get => playable;
        set
        {
            if (playable == value) return;
            playable = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }
    /// <summary>Concluído com mídia, ou torrent com mídia ainda baixando.</summary>
    public bool CanPlay => Entry.State == TransferState.Completed ? !Missing && Playable is not (null or MediaKind.None) : IsTorrent && HasMedia == true && Entry.State == TransferState.Running;
    public System.Windows.Visibility WatchVisibility => Show(CanPlay);
    /// <summary>O botão de reproduzir toma o lugar da porcentagem.</summary>
    public System.Windows.Visibility BigPercentVisibility => Show(!CanPlay);
    public bool IsPicture => Playable == MediaKind.Image;
    public bool Done => Entry.State == TransferState.Completed;
    /// <summary>Com o botão no lugar da porcentagem, ela vai para junto do tamanho.</summary>
    public string AmountText => CanPlay && !Done && BigPercent != "—" ? $"{BigPercent}% · {Amount}" : Amount;
    public string PlayLabel => Entry.State != TransferState.Completed ? "Assistir" : Playable == MediaKind.Image ? "Ver imagem" : "Reproduzir";
    /// <summary>A chave Compartilhando aparece em todo torrent concluído por inteiro, ligada ou desligada.</summary>
    public System.Windows.Visibility ShareVisibility => Show(Entry.CanSeed && !Missing);
    public bool Sharing => Entry.Seeding;
    public string ShareText => Ui.T("Compartilhando");
    public string ShareOffText => Ui.T("Desligada");
    public string ShareTip => Ui.T(Sharing ? "Outras pessoas podem baixar este torrent de você. Clique para desligar." :
        "Ninguém baixa este torrent de você. Clique para voltar a compartilhar.");
    /// <summary>Pode procurar mais fontes: o motor está com este torrent aberto.</summary>
    public bool CanSearch => IsTorrent && Entry.Swarm is { Phase: not "Finalizando" } && (Entry.State == TransferState.Running || Entry.Seeding);
    public bool Searching => Entry.Swarm?.Searching == true;
    public System.Windows.Visibility SearchVisibility => Show(CanSearch);
    public string SearchText => Ui.T(Searching ? "Procurando mais fontes…" : "Procurar mais fontes");
    public System.Windows.Visibility PeersVisibility => Show(IsTorrent && Peers.Count > 0);
    public System.Windows.Visibility NoPeersVisibility => Show(IsTorrent && Peers.Count == 0);
    public System.Windows.Visibility HttpVisibility => Show(!IsTorrent);
    public string NoPeersText => Ui.T(CanSearch ? "Nenhuma conexão ainda. As fontes aparecem aqui assim que respondem." : "As conexões aparecem aqui enquanto o torrent baixa ou compartilha.");
    /// <summary>Um item por computador conectado, na ordem em que chegaram.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PeerLine> Peers { get; } = [];
    private int arrived;
    private void UpdatePeers()
    {
        // Com a lista fechada, nada é montado: um torrent popular tem centenas de conexões.
        var now = !Expanded || Entry.Swarm is not { } swarm ? [] : swarm.Connected.DistinctBy(peer => peer.Address).ToDictionary(peer => peer.Address);
        for (var i = Peers.Count - 1; i >= 0; i--)
            if (now.Remove(Peers[i].Address, out var peer)) Peers[i].Update(peer);
            else Peers.RemoveAt(i);
        foreach (var peer in now.Values) Peers.Add(new PeerLine(peer, ++arrived));
        if (!Expanded) arrived = 0;
    }
    private bool copied;
    /// <summary>O link magnet acabou de ir para a área de transferência.</summary>
    public bool Copied
    {
        get => copied;
        set { copied = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MagnetText))); }
    }
    public string MagnetText => Ui.T(Copied ? "Copiado" : "Copiar magnet");
    public string WatchText => Ui.T(PlayLabel);
    private string SwarmText
    {
        get
        {
            if (Entry.Swarm is not { } swarm) return Entry.Uploaded > 0 ? "BitTorrent · " + string.Format(Ui.T("{0} enviados"), Bytes(Entry.Uploaded)) : "BitTorrent";
            var parts = new List<string>();
            if (Entry.State == TransferState.Running)
            {
                if (swarm.Searching) parts.Add(Ui.T("Procurando mais fontes…"));
                else if (swarm.Peers > 0) parts.Add(string.Format(Ui.T("{0} seeds, {1} leechers"), swarm.Seeds, swarm.Peers - swarm.Seeds));
                if (swarm.Waiting > 0) parts.Add(string.Format(Ui.T("{0} a conectar"), swarm.Waiting));
            }
            else if (Entry.Seeding)
                parts.Add(swarm.Peers == 1 ? Ui.T("1 pessoa conectada") : string.Format(Ui.T("{0} pessoas conectadas"), swarm.Peers));
            if (swarm.UploadRate > 0) parts.Add($"↑ {Bytes(swarm.UploadRate)}/s");
            if (swarm.Uploaded > 0) parts.Add(string.Format(Ui.T("{0} enviados"), Bytes(swarm.Uploaded)));
            return parts.Count == 0 ? "BitTorrent" : string.Join(" · ", parts);
        }
    }
    public string Format => IsTorrent ? "TOR" : System.IO.Path.GetExtension(Title).TrimStart('.').ToUpperInvariant() switch
    {
        "" => "ARQ",
        { Length: > 5 } => "ARQ",
        var ext => ext
    };
    public string ProgressText => Entry.Total is null ? "—" : $"{Percent:0.#}%";
    /// <summary>Tom do estado; as cores de cada tom ficam no tema.</summary>
    public string Tone => Entry.State switch
    {
        TransferState.Completed => Missing ? "bad" : "ok",
        TransferState.Failed => "bad",
        TransferState.Running => "run",
        _ => "quiet"
    };
    /// <summary>Recebendo dados agora: a luz corre pela régua de progresso.</summary>
    public bool Moving => Entry.State == TransferState.Running && Entry.Received > 0;
    public bool HasError => Entry.Error is not null || Missing;
    /// <summary>Porcentagem em destaque à esquerda; sem tamanho conhecido, um travessão.</summary>
    public string BigPercent => Entry.Total is null && Entry.State != TransferState.Completed ? "—" : $"{Math.Floor(Percent):0}";
    public System.Windows.Visibility PercentVisibility => Show(BigPercent != "—");
    public string Moment => $"{Day} {Time}";
    public System.Windows.Visibility FormatVisibility => Show(!IsTorrent);
    public System.Windows.Visibility MissingVisibility => Missing ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    private bool missing;
    /// <summary>Concluído, mas o arquivo já não está na pasta. Quem verifica o disco é o Dashboard, fora da interface.</summary>
    public bool Missing
    {
        get => missing && Entry.State == TransferState.Completed;
        set
        {
            if (missing == value) return;
            missing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }
    /// <summary>Unidade desconectada não conta como arquivo excluído.</summary>
    public static bool FileGone(string path) => !System.IO.Path.Exists(path) && System.IO.Directory.Exists(System.IO.Path.GetPathRoot(path));
    public string Location => Entry.Error ?? Entry.Output ?? Entry.Request.Folder;
    public string SourceLabel => IsTorrent ? Entry.Swarm is { } swarm ? swarm.Peers == 1 ? Ui.T("1 conexão") : $"{swarm.Peers}{Ui.T(" conexões")}" : Ui.T("Conexões") : (Sources.Length == 1 ? Ui.T("1 fonte") : $"{Sources.Length}{Ui.T(" fontes")}") +
        (InUse == 0 ? "" : InUse == 1 ? Ui.T(" · 1 conexão") : $" · {InUse}{Ui.T(" conexões")}");
    private int InUse => (Entry.Connections ?? []).Where(connection => connection.Status != ConnectionStats.Refused).Sum(connection => connection.Parallel);
    public ConnectionLine[] Connections { get; private set; } = [];
    private readonly Dictionary<int, SpeedWindow> samples = [];
    public SourceLine[] Sources { get; private set; } = [];
    public string ActionText => Entry.State switch
    {
        TransferState.Completed => Ui.T(IsTorrent ? "Mostrar na pasta" : "Mostrar arquivo"),
        TransferState.Running or TransferState.Queued => Ui.T("Pausar"),
        TransferState.Pausing => Ui.T("Pausando…"),
        TransferState.Failed => Ui.T("Tentar de novo"),
        _ => Ui.T("Retomar")
    };
    /// <summary>Não terminou: oferece Cancelar no lugar da lixeira.</summary>
    public bool Unfinished => Entry.State is TransferState.Queued or TransferState.Running or TransferState.Pausing or TransferState.Paused;
    public System.Windows.Visibility CancelVisibility => Unfinished ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility RemoveVisibility => Unfinished ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public bool CanAct => Entry.State != TransferState.Pausing && !Missing;
    public Transfer Entry { get; private set; } = entry;
    public double BytesPerSecond { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Item oculto: continua na lista, com o conteúdo borrado.</summary>
    public bool Veiled => Entry.Hidden;
    /// <summary>Oculto e ainda por terminar: a barra de progresso fica nítida.</summary>
    public bool GaugeVeiled => Veiled && !Unfinished;
    /// <summary>Nome da linha para leitores de tela, sem revelar um item oculto.</summary>
    public string SpokenTitle => Veiled ? Ui.T("Item oculto") : Title;
    public string Title => Entry.Output is { } output ? System.IO.Path.GetFileName(output) : Entry.DisplayName;
    public string Origin => IsTorrent ? SwarmText : new Uri(Entry.Request.Url).Host;
    public string Status => Entry.State switch
    {
        TransferState.Queued => Ui.T(UserSettings.Current.AllowStart ? "Na fila" : "Aguardando horário"),
        TransferState.Running when Entry.Swarm is { Phase.Length: > 0 } swarm => Ui.T(swarm.Phase),
        TransferState.Running when Entry.Total == Entry.Received => Ui.T("Finalizando"),
        TransferState.Running => Ui.T("Baixando"),
        TransferState.Paused => Ui.T("Pausado"), TransferState.Pausing => Ui.T("Pausando"),
        TransferState.Completed => Ui.T(Missing ? "Excluído" : "Concluído"), TransferState.Failed => Ui.T("Falha"), _ => ""
    };
    public string Amount => Entry.Total is { } total && Entry.State != TransferState.Completed ? $"{Bytes(Entry.Received)} / {Bytes(total)}" : Bytes(Entry.Received);
    public double Percent => Entry.State == TransferState.Completed ? 100 :
        Entry.Total is > 0 ? Math.Clamp(Entry.Received * 100.0 / Entry.Total.Value, 0, 99.9) : 0;
    public string Rate => BytesPerSecond >= 1 ? Bytes(BytesPerSecond) + "/s" : "—";
    /// <summary>Na lista, a velocidade só aparece enquanto baixa.</summary>
    public string LiveRate => Entry.State == TransferState.Running ? Rate : "";
    public string Remaining => Eta == "—" ? "" : $"{Ui.T("Restam")} {Eta}";
    // Data mostrada: quando terminou; antes disso, quando entrou na fila. Itens antigos, sem data, usam a do arquivo.
    private DateTimeOffset? legacyDate;
    private bool legacyChecked;
    private DateTimeOffset? When
    {
        get
        {
            if ((Entry.Finished ?? Entry.Added) is { } known) return known;
            if (!legacyChecked)
            {
                legacyChecked = true;
                try
                {
                    if (Entry.Output is { } output && System.IO.File.Exists(output))
                        legacyDate = new DateTimeOffset(System.IO.File.GetLastWriteTime(output));
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException) { }
            }
            return legacyDate;
        }
    }
    public string Day => When is { } when
        ? when.LocalDateTime.Date == DateTime.Today ? Ui.T("Hoje")
        : when.LocalDateTime.Date == DateTime.Today.AddDays(-1) ? Ui.T("Ontem") : when.LocalDateTime.ToString("d")
        : "—";
    public string Time => When is { } when ? when.LocalDateTime.ToString("t") : "";
    public string? DateTip => string.Join("\n", new[] {
        Entry.Added is { } added ? Ui.T("Adicionado em") + " " + added.LocalDateTime.ToString("g") : null,
        Entry.Finished is { } finished ? Ui.T("Concluído em") + " " + finished.LocalDateTime.ToString("g") : null }
        .Where(line => line != null)) is { Length: > 0 } tip ? tip : null;
    public string Eta => BytesPerSecond > 0 && Entry.Total > Entry.Received
        ? Duration((Entry.Total.Value - Entry.Received) / BytesPerSecond) : "—";

    internal void Update(Transfer value, double now)
    {
        var stats = value.Sources ?? new[] { value.Request.Url }.Concat(value.Request.Mirrors ?? [])
            .Select(url => new SourceStats(value.IsTorrent ? "BitTorrent" : new Uri(url).Host, 0, 0, 0, 0,
                value.State == TransferState.Completed ? Ui.T("Sem histórico") : Ui.T("Aguardando"))).ToArray();
        if (rates.Length != stats.Length || value.State != Entry.State)
            rates = stats.Select(_ => new SpeedWindow()).ToArray();
        for (var i = 0; i < stats.Length; i++) rates[i].Add(now, stats[i].Bytes);
        BytesPerSecond = value.State == TransferState.Running ? rates.Sum(rate => rate.Speed) : 0;
        Sources = stats.Select((source, i) => new SourceLine(source, i, value.State == TransferState.Running ? rates[i].Speed : 0, value.State)).ToArray();
        if (Entry.State != value.State)
            samples.Clear();
        Connections = (value.Connections ?? []).Select(connection =>
        {
            if (!samples.TryGetValue(connection.Number, out var rate)) samples[connection.Number] = rate = new();
            rate.Add(now, connection.Traffic);
            return new ConnectionLine(connection, rate.Speed, value.State);
        }).ToArray();
        Entry = value;
        UpdatePeers();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    internal static string Bytes(double value)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        // Até MB em números inteiros; a partir de GB uma casa decimal (ex.: 2,3 GB).
        return index < 3 ? $"{value:0} {units[index]}" : $"{value:0.#} {units[index]}";
    }

    internal static string Duration(double seconds)
    {
        var s = Math.Max(1, Math.Ceiling(seconds));
        if (s >= 86400) return $"{s / 86400:0.#} d";
        if (s >= 3600) return $"{s / 3600:0.#} h";
        if (s >= 60) return $"{s / 60:0.#} min";
        return $"{s:0} s";
    }
}


public sealed class SourceLine(SourceStats source, int index, double rate, TransferState state)
{
    public string Name => (index == 0 ? Ui.T("Principal") : $"{Ui.T("Espelho")} {index}") + "  ·  " + source.Host;
    public string Speed => state == TransferState.Running ? TransferRow.Bytes(rate) + "/s" : "—";
    public string Average => source.Seconds > 0 ? TransferRow.Bytes(source.Bytes / source.Seconds) + "/s" : "—";
    public string Traffic => source.State == Ui.T("Sem histórico") ? "—" : TransferRow.Bytes(source.Bytes);
    public string Activity => source.Connections > 0
        ? (source.Connections == 1 ? "1 conexão" : $"{source.Connections}{Ui.T(" conexões")}")
        : source.Failures > 0 ? $"{source.Failures} falha(s)"
        : source.Bytes > 0 ? (state == TransferState.Completed ? Ui.T("Concluída") : Ui.T("Inativa")) : Ui.T(source.State);
}

public sealed class ConnectionLine(ConnectionStats data, double rate, TransferState state)
{
    public string Number => data.Number.ToString("D2");
    public string Host => data.Host + (data.Parallel > 1 ? $" · {data.Parallel}{Ui.T(" conexões")}" : "");
    public string Status => state == TransferState.Paused && data.Status != "Concluída" ? Ui.T("Pausada") : Ui.T(data.Status);
    public string Speed => state == TransferState.Running && data.Status == "Baixando"
        ? TransferRow.Bytes(rate) + "/s" : "—";
    public string Average => data.Seconds > 0 ? TransferRow.Bytes(data.Traffic / data.Seconds) + "/s" : "—";
    public string Traffic => TransferRow.Bytes(data.Traffic);
    public double Percent => data.Length > 0 ? Math.Clamp(100d * data.Received / data.Length.Value, 0, 100)
        : data.Status == "Concluída" ? 100 : 0;
    public string Range => data.Length is > 0 ? $"Bytes {data.Start:N0} – {data.Start + data.Length - 1:N0}" : Ui.T("Fluxo único");
    public string Progress => data.Length is > 0 ? $"{Percent:0.#}%" : TransferRow.Bytes(data.Received);
}

/// <summary>Um seed ou leecher conectado. Atualiza no lugar, para a lista não pular enquanto a velocidade muda.</summary>
public sealed class PeerLine(PeerStats peer, int number) : INotifyPropertyChanged
{
    private PeerStats peer = peer;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Address => peer.Address;
    public string Number => number.ToString("D2");
    public string Client => peer.Client.Length > 0 ? peer.Client : "—";
    public bool Seed => peer.Seed;
    public string Role => peer.Seed ? "Seed" : "Leecher";
    public string RoleTip => Ui.T(peer.Seed ? "Tem o arquivo completo e envia para você." : "Ainda está baixando: troca partes com você.") + "\n" +
        Ui.T(peer.Incoming ? "Esta pessoa se conectou a você." : "O RBDM se conectou a esta pessoa.");
    public double Percent => peer.Percent;
    public string PercentText => $"{peer.Percent:0}%";
    public string Down => peer.DownloadRate > 0 ? TransferRow.Bytes(peer.DownloadRate) + "/s" : "—";
    public string Up => peer.UploadRate > 0 ? TransferRow.Bytes(peer.UploadRate) + "/s" : "—";
    public string Total => $"↓ {TransferRow.Bytes(peer.Received)}  ↑ {TransferRow.Bytes(peer.Sent)}";
    internal void Update(PeerStats value)
    {
        if (peer == value) return;
        peer = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

/// <summary>
/// Velocidade média dos últimos 3 segundos. O instante entre dois trechos não aparece como zero, e uma parada de
/// verdade continua aparecendo: sem nada novo em 3 segundos, o valor é zero.
/// </summary>
public sealed class SpeedWindow
{
    private readonly Queue<(double Time, long Bytes)> points = [];
    private (double Time, long Bytes) last = (double.NegativeInfinity, 0);
    public double Speed { get; private set; }

    public void Add(double now, long bytes)
    {
        if (now - last.Time < 0.4) return;
        // Recomeçou do zero, ou voltou a andar depois de parado: a espera não puxa a média para baixo.
        if (bytes < last.Bytes) points.Clear();
        else if (Speed == 0 && bytes > last.Bytes && points.Count > 0)
        {
            points.Clear();
            points.Enqueue(last);
        }
        points.Enqueue(last = (now, bytes));
        while (points.Count > 2 && now - points.ElementAt(1).Time >= 3) points.Dequeue();
        var first = points.Peek();
        Speed = now > first.Time ? (bytes - first.Bytes) / (now - first.Time) : 0;
    }
}

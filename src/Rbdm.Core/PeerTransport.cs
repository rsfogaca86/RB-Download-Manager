using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using MonoTorrent;
using MonoTorrent.Connections;
using MonoTorrent.Connections.Dht;
using MonoTorrent.Connections.Peer;
using MonoTorrent.Messages.Peer.Libtorrent;
using ReusableTasks;

namespace Rbdm.Core;

/// <summary>
/// Liga o motor de torrents às fontes por TCP e por uTP. O MonoTorrent só faz TCP, e muitas fontes atrás de roteadores
/// só são alcançáveis por UDP. Cada fonte é tentada pelos dois caminhos e fica o primeiro que responder.
/// </summary>
internal sealed class PeerTransport
{
    /// <summary>O TCP sai na frente: quando os dois funcionam, ele rende mais.</summary>
    private static readonly TimeSpan HeadStart = TimeSpan.FromMilliseconds(300);
    /// <summary>Só para os testes: ignora o TCP.</summary>
    internal static bool UtpOnly { get; set; }
    /// <summary>Conexões uTP abertas desde o início, para testes e diagnóstico.</summary>
    internal static int Opened;

    private readonly UtpSocket four = new(), six = new();

    /// <summary>
    /// No MonoTorrent 3.0.2, duas fontes que conectam no mesmo instante mexem juntas na mesma fila (PeerExchangeManager)
    /// e isso derruba o programa. A fila só serve para repassar as nossas conexões aos outros. Aqui ela deixa de ser
    /// criada; as listas de fontes que os outros mandam continuam valendo. Falso se a biblioteca mudar por dentro.
    /// </summary>
    internal static bool Steady { get; } = KeepSteady();

    private static bool KeepSteady()
    {
        // O nome da extensão é copiado uma vez, na primeira vez em que a classe é usada: ela precisa não o encontrar.
        if (typeof(ExtensionMessage).GetField("SupportedMessages", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null)
            is not List<ExtensionSupport> offered) return false;
        var kept = offered.ToArray();
        offered.RemoveAll(item => item.Name == "ut_pex");
        try { RuntimeHelpers.RunClassConstructor(typeof(PeerExchangeMessage).TypeHandle); }
        finally
        {
            offered.Clear();
            offered.AddRange(kept);
        }
        return PeerExchangeMessage.Support.Name is null && offered.Any(item => item.Name == "ut_pex");
    }

    public Factories Apply(Factories parts) => parts
        .WithPeerConnectionCreator("ipv4", uri => new Outgoing(uri, four))
        .WithPeerConnectionCreator("ipv6", uri => new Outgoing(uri, six))
        .WithPeerConnectionListenerCreator(at => new Listener(at, at.AddressFamily == AddressFamily.InterNetwork ? four : six))
        .WithDhtListenerCreator(at => new Dht(at, four));

    /// <summary>Escuta TCP e uTP na mesma porta, que é a informada aos rastreadores.</summary>
    private sealed class Listener : IPeerConnectionListener
    {
        private readonly PeerConnectionListener tcp;
        private readonly UtpSocket utp;
        private bool sharing;

        public event EventHandler<PeerConnectionEventArgs>? ConnectionReceived;
        public event EventHandler<EventArgs>? StatusChanged;

        public Listener(IPEndPoint at, UtpSocket utp)
        {
            this.utp = utp;
            tcp = new(at);
            tcp.StatusChanged += (_, e) => StatusChanged?.Invoke(this, e);
            tcp.ConnectionReceived += (_, e) => ConnectionReceived?.Invoke(this, e);
        }

        public IPEndPoint? LocalEndPoint => tcp.LocalEndPoint;
        public IPEndPoint PreferredLocalEndPoint => tcp.PreferredLocalEndPoint;
        public ListenerStatus Status => tcp.Status;

        public void Start()
        {
            tcp.Start();
            if (sharing) return;
            // Sem a porta UDP, o torrent segue só por TCP.
            try { utp.Open(tcp.LocalEndPoint ?? PreferredLocalEndPoint); }
            catch (SocketException) { return; }
            sharing = true;
            utp.Accepted += Accept;
        }

        public void Stop()
        {
            tcp.Stop();
            if (!sharing) return;
            sharing = false;
            utp.Accepted -= Accept;
            utp.Close();
        }

        private void Accept(UtpConnection connection)
        {
            Interlocked.Increment(ref Opened);
            if (ConnectionReceived is { } received) received(this, new(new Incoming(connection), null));
            else connection.Dispose();
        }
    }

    /// <summary>A DHT divide a porta UDP com o uTP, como nos outros programas.</summary>
    private sealed class Dht(IPEndPoint at, UtpSocket utp) : SocketListener(at), IDhtListener
    {
        public event Action<ReadOnlyMemory<byte>, IPEndPoint>? MessageReceived;

        protected override void Start(CancellationToken token)
        {
            base.Start(token);
            utp.Open(PreferredLocalEndPoint);
            LocalEndPoint = utp.Local;
            utp.Other += Forward;
            token.Register(() =>
            {
                utp.Other -= Forward;
                utp.Close();
            });
        }

        private void Forward(ReadOnlyMemory<byte> data, IPEndPoint from) => MessageReceived?.Invoke(data, from);

        public Task SendAsync(ReadOnlyMemory<byte> buffer, IPEndPoint endpoint) => utp.SendAsync(buffer, endpoint);
    }

    private sealed class Incoming(UtpConnection connection) : IPeerConnection
    {
        public ReadOnlyMemory<byte> AddressBytes { get; } = connection.EndPoint.Address.GetAddressBytes();
        public bool CanReconnect => false;
        public bool Disposed { get; private set; }
        public IPEndPoint EndPoint => connection.EndPoint;
        public bool IsIncoming => true;
        public Uri Uri { get; } = new((connection.EndPoint.AddressFamily == AddressFamily.InterNetwork ? "ipv4://" : "ipv6://") + connection.EndPoint);
        public ReusableTask ConnectAsync() => throw new InvalidOperationException("A conexão já chegou aberta.");
        public async ReusableTask<int> ReceiveAsync(Memory<byte> buffer) => await connection.ReceiveAsync(buffer).ConfigureAwait(false);
        public async ReusableTask<int> SendAsync(Memory<byte> buffer) => await connection.SendAsync(buffer).ConfigureAwait(false);
        public void Dispose()
        {
            Disposed = true;
            connection.Dispose();
        }
    }

    private sealed class Outgoing : IPeerConnection
    {
        private readonly SocketPeerConnection tcp;
        private readonly UtpSocket socket;
        private readonly Lock gate = new();
        private UtpConnection? utp;
        private readonly CancellationTokenSource stop = new();
        private volatile bool overUtp;

        public Outgoing(Uri uri, UtpSocket socket)
        {
            this.socket = socket;
            tcp = new(uri, new SocketConnector());
        }

        public ReadOnlyMemory<byte> AddressBytes => tcp.AddressBytes;
        public bool CanReconnect => true;
        public bool Disposed { get; private set; }
        public IPEndPoint EndPoint => tcp.EndPoint;
        public bool IsIncoming => false;
        public Uri Uri => tcp.Uri;

        public async ReusableTask ConnectAsync()
        {
            var first = UtpOnly ? Task.FromException(new SocketException((int)SocketError.ConnectionRefused)) : TcpAsync();
            var second = UtpAsync(first);
            var winner = await Task.WhenAny(first, second).ConfigureAwait(false);
            if (!winner.IsCompletedSuccessfully) winner = winner == first ? second : first;
            // Quem perder a corrida pode falhar depois, sem ninguém esperando.
            _ = first.ContinueWith(task => task.Exception, TaskScheduler.Default);
            _ = second.ContinueWith(task => task.Exception, TaskScheduler.Default);
            await winner.ConfigureAwait(false);
            overUtp = winner == second;
            if (overUtp) { tcp.Dispose(); Interlocked.Increment(ref Opened); }
            else { stop.Cancel(); lock (gate) utp?.Dispose(); }
            if (Disposed) throw new SocketException((int)SocketError.Shutdown);
        }

        private async Task TcpAsync() => await tcp.ConnectAsync();

        private async Task UtpAsync(Task tcpAttempt)
        {
            // Recusado por TCP, não há por que esperar.
            await Task.WhenAny(tcpAttempt, Task.Delay(HeadStart, stop.Token)).ConfigureAwait(false);
            Task connecting;
            lock (gate)
            {
                stop.Token.ThrowIfCancellationRequested();
                if (tcpAttempt.IsCompletedSuccessfully) throw new OperationCanceledException();
                utp = socket.Connect(tcp.EndPoint) ?? throw new SocketException((int)SocketError.NetworkUnreachable);
                connecting = utp.ConnectAsync();
            }
            await connecting.ConfigureAwait(false);
        }

        public async ReusableTask<int> ReceiveAsync(Memory<byte> buffer) => overUtp
            ? await utp!.ReceiveAsync(buffer).ConfigureAwait(false) : await tcp.ReceiveAsync(buffer);

        public async ReusableTask<int> SendAsync(Memory<byte> buffer) => overUtp
            ? await utp!.SendAsync(buffer).ConfigureAwait(false) : await tcp.SendAsync(buffer);

        public void Dispose()
        {
            lock (gate)
            {
                if (Disposed) return;
                Disposed = true;
                stop.Cancel();
                utp?.Dispose();
            }
            tcp.Dispose();
        }
    }
}

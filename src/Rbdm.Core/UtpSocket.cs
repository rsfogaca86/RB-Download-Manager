using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Rbdm.Core;

/// <summary>
/// uTP (BEP 29): conexões confiáveis sobre UDP, usadas pelo uTorrent, qBittorrent e outros. Uma porta UDP atende todas
/// as conexões; o que não for uTP (a DHT usa a mesma porta) sai por Other.
/// </summary>
internal sealed class UtpSocket
{
    internal const int Header = 20;
    private const int MaxIncoming = 500;
    internal readonly record struct Key(SocketAddress Address, ushort Id);

    /// <summary>Só para os testes: descarta pacotes de propósito.</summary>
    internal static Func<bool>? Lose { get; set; }

    internal readonly ConcurrentDictionary<Key, UtpConnection> Connections = new();
    private readonly Lock gate = new();
    private Socket? socket;
    private Timer? timer;
    private int users;

    /// <summary>Alguém de fora se conectou e já mandou os primeiros dados.</summary>
    public event Action<UtpConnection>? Accepted;
    public event Action<ReadOnlyMemory<byte>, IPEndPoint>? Other;

    public IPEndPoint? Local { get; private set; }

    /// <summary>Quem abre primeiro escolhe a porta; os demais compartilham.</summary>
    public void Open(IPEndPoint at)
    {
        lock (gate)
        {
            if (socket is null)
            {
                var made = new Socket(at.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                try
                {
                    if (at.AddressFamily == AddressFamily.InterNetworkV6) made.DualMode = false;
                    // Sem isto, no Windows, um computador que sumiu faz a leitura de todos os outros falhar.
                    if (OperatingSystem.IsWindows()) made.IOControl(unchecked((int)0x9800000C), [0], null);
                    made.ReceiveBufferSize = 4 * 1024 * 1024;
                    made.SendBufferSize = 1024 * 1024;
                    made.Bind(at);
                }
                catch { made.Dispose(); throw; }
                socket = made;
                Local = (IPEndPoint)made.LocalEndPoint!;
                timer = new Timer(_ => Tick(), null, 50, 50);
                new Thread(() => Receive(made)) { IsBackground = true, Name = "RBDM uTP" }.Start();
            }
            users++;
        }
    }

    public void Close()
    {
        lock (gate)
        {
            if (users == 0 || --users > 0) return;
            timer?.Dispose();
            foreach (var connection in Connections.Values) connection.Dispose();
            socket?.Dispose();
            (socket, timer, Local) = (null, null, null);
        }
    }

    public UtpConnection? Connect(IPEndPoint to)
    {
        if (socket is null) return null;
        var address = to.Serialize();
        while (true)
        {
            var id = (ushort)RandomNumberGenerator.GetInt32(1, 65535);
            var connection = new UtpConnection(this, to, address, id, (ushort)(id + 1));
            if (Connections.TryAdd(new(address, id), connection)) return connection;
        }
    }

    internal void Remove(UtpConnection connection) => Connections.TryRemove(new(connection.Address, connection.ReceiveId), out _);

    public Task SendAsync(ReadOnlyMemory<byte> data, IPEndPoint to)
    {
        Send(data.Span, to.Serialize());
        return Task.CompletedTask;
    }

    internal void Send(ReadOnlySpan<byte> data, SocketAddress to)
    {
        if (Lose?.Invoke() == true) return;
        // Um envio que falha é um pacote perdido: quem precisa dele repete.
        try { socket?.SendTo(data, SocketFlags.None, to); }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
    }

    private void Tick()
    {
        foreach (var connection in Connections.Values) connection.Tick();
    }

    private void Receive(Socket from)
    {
        var buffer = GC.AllocateUninitializedArray<byte>(65536);
        var sender = new SocketAddress(from.AddressFamily);
        var waiting = new List<UtpConnection>();
        while (true)
        {
            try
            {
                sender.Size = SocketAddress.GetMaximumAddressSize(from.AddressFamily);
                var size = from.ReceiveFrom(buffer, SocketFlags.None, sender);
                Handle(buffer.AsSpan(0, size), sender, waiting);
                // Uma confirmação vale por vários pacotes que chegaram juntos.
                if (waiting.Count == 0 || waiting.Count < 32 && from.Available > 0) continue;
                foreach (var connection in waiting) connection.Acknowledge();
                waiting.Clear();
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException)
            {
                if (socket != from) return;
                Thread.Sleep(1);
            }
        }
    }

    private void Handle(ReadOnlySpan<byte> data, SocketAddress sender, List<UtpConnection> waiting)
    {
        if (data.Length < Header || (data[0] & 15) != 1 || data[0] >> 4 > 4)
        {
            if (data.Length > 0 && Other is { } other)
                try { other(data.ToArray(), Address(sender)); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            return;
        }
        if (Lose?.Invoke() == true) return;
        var type = (UtpType)(data[0] >> 4);
        var id = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        // Os campos extras vêm em cadeia; só o que confirma pacotes fora de ordem interessa.
        ReadOnlySpan<byte> selective = [];
        var at = Header;
        for (var next = data[1]; next != 0;)
        {
            if (at + 2 > data.Length || at + 2 + data[at + 1] > data.Length) return;
            var (following, length) = (data[at], data[at + 1]);
            if (next == 1) selective = data.Slice(at + 2, length);
            at += 2 + length;
            next = following;
        }
        if (type == UtpType.Syn)
        {
            Incoming(data, sender, id);
            return;
        }
        if (!Connections.TryGetValue(new(sender, id), out var connection))
        {
            // Quem reinicia a conexão usa o próprio número, não o nosso.
            if (type == UtpType.Reset)
            {
                if ((Connections.TryGetValue(new(sender, (ushort)(id - 1)), out connection) && connection.SendId == id) ||
                    (Connections.TryGetValue(new(sender, (ushort)(id + 1)), out connection) && connection.SendId == id)) connection.Dispose(false);
            }
            else if (type is UtpType.Data or UtpType.Fin) Reset(sender, id, BinaryPrimitives.ReadUInt16BigEndian(data[16..]));
            return;
        }
        if (type == UtpType.Reset) { connection.Dispose(false); return; }
        if (connection.Handle(type, data, selective, data[at..])) waiting.Add(connection);
        if (connection.TakeAnnounce()) Accepted?.Invoke(connection);
    }

    private void Incoming(ReadOnlySpan<byte> data, SocketAddress sender, ushort id)
    {
        var key = new Key(sender, (ushort)(id + 1));
        if (!Connections.TryGetValue(key, out var connection))
        {
            if (Accepted is null || Connections.Values.Count(item => item.IsIncoming) >= MaxIncoming) { Reset(sender, id, 0); return; }
            var address = new SocketAddress(sender.Family, sender.Size);
            sender.Buffer.Span[..sender.Size].CopyTo(address.Buffer.Span);
            connection = new UtpConnection(this, Address(sender), address, key.Id, id, BinaryPrimitives.ReadUInt16BigEndian(data[16..]));
            if (!Connections.TryAdd(key with { Address = address }, connection)) return;
        }
        if (connection.IsIncoming) connection.Acknowledge();
    }

    private void Reset(SocketAddress to, ushort id, ushort acknowledged)
    {
        Span<byte> packet = stackalloc byte[Header];
        packet.Clear();
        packet[0] = (int)UtpType.Reset << 4 | 1;
        BinaryPrimitives.WriteUInt16BigEndian(packet[2..], id);
        BinaryPrimitives.WriteUInt16BigEndian(packet[18..], acknowledged);
        Send(packet, to);
    }

    private static IPEndPoint Address(SocketAddress from) =>
        (IPEndPoint)new IPEndPoint(from.Family == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0).Create(from);
}

internal enum UtpType { Data, Fin, State, Reset, Syn }

/// <summary>Uma conexão uTP: entrega em ordem, repete o que se perdeu e cede espaço quando a rede enche (LEDBAT).</summary>
internal sealed class UtpConnection : IDisposable
{
    private const int Capacity = 1024 * 1024, Overhead = 128, SendCapacity = 512 * 1024, MaxAhead = 2048;
    private const double Target = 100_000, Growth = 3000;
    private static readonly double Micro = 1_000_000d / Stopwatch.Frequency;

    private sealed class Packet(byte[] data, int length)
    {
        public readonly byte[] Data = data;
        public int Length = length, Sends;
        public ushort Number;
        public long SentAt;
        public bool Done, Lost;
    }

    private readonly UtpSocket owner;
    private readonly Lock gate = new();
    private readonly int size;
    private readonly TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource? reader, writer;

    // Recepção
    private readonly Queue<(byte[] Data, int Length)> ready = new();
    private readonly Dictionary<ushort, (byte[] Data, int Length)> ahead = [];
    private int readyOffset, held, advertised = Capacity;
    private ushort received;
    private ushort? end;
    private bool finished, owes, announced;
    private uint theirDelay;

    // Envio
    private readonly List<Packet> flight = [];
    private readonly Queue<Packet> unsent = new();
    private Packet? tail;
    private int outstanding, unsentBytes, repeats, timeouts;
    private long remoteWindow = Capacity, lastCut, lastProgress, lastSent, lastHeard, opened;
    private ushort next;
    private double window, rtt, variation, timeout = 1_000_000;
    private bool starting = true, open, closed;
    private uint baseDelay, previousBase;
    private bool hasBase;
    private long baseSince;

    public SocketAddress Address { get; }
    public IPEndPoint EndPoint { get; }
    public ushort ReceiveId { get; }
    public ushort SendId { get; }
    public bool IsIncoming { get; }

    private UtpConnection(UtpSocket owner, IPEndPoint endPoint, SocketAddress address, ushort receiveId, ushort sendId, bool incoming)
    {
        (this.owner, EndPoint, Address, ReceiveId, SendId, IsIncoming) = (owner, endPoint, address, receiveId, sendId, incoming);
        // Cabe em conexões PPPoE e VPN comuns; em IPv6 ninguém divide pacotes no caminho, então vale o mínimo garantido.
        size = (endPoint.AddressFamily == AddressFamily.InterNetwork ? 1400 : 1232) - UtpSocket.Header;
        window = 4 * size;
        opened = lastSent = lastHeard = lastProgress = Now;
    }

    /// <summary>Saída.</summary>
    public UtpConnection(UtpSocket owner, IPEndPoint endPoint, SocketAddress address, ushort receiveId, ushort sendId)
        : this(owner, endPoint, address, receiveId, sendId, false) => next = 1;

    /// <summary>Chegada, a partir do pedido do outro lado.</summary>
    public UtpConnection(UtpSocket owner, IPEndPoint endPoint, SocketAddress address, ushort receiveId, ushort sendId, ushort first)
        : this(owner, endPoint, address, receiveId, sendId, true) =>
        (next, received, open) = ((ushort)RandomNumberGenerator.GetInt32(1, 65535), first, true);

    private static long Now => (long)(Stopwatch.GetTimestamp() * Micro);

    // ---- Uso -------------------------------------------------------------------------------------------------

    public Task ConnectAsync()
    {
        lock (gate)
        {
            if (closed) throw new SocketException((int)SocketError.Shutdown);
            SendSyn();
        }
        return connected.Task;
    }

    /// <summary>Zero quando a conexão terminou.</summary>
    public async ValueTask<int> ReceiveAsync(Memory<byte> buffer)
    {
        while (true)
        {
            Task wait;
            lock (gate)
            {
                if (ready.Count > 0) return Take(buffer.Span);
                if (finished || closed) return 0;
                wait = (reader ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
            await wait.ConfigureAwait(false);
        }
    }

    private int Take(Span<byte> buffer)
    {
        var copied = 0;
        while (copied < buffer.Length && ready.TryPeek(out var first))
        {
            var part = Math.Min(first.Length - readyOffset, buffer.Length - copied);
            first.Data.AsSpan(readyOffset, part).CopyTo(buffer[copied..]);
            copied += part;
            readyOffset += part;
            if (readyOffset < first.Length) break;
            ready.Dequeue();
            readyOffset = 0;
            held -= first.Length + Overhead;
            ArrayPool<byte>.Shared.Return(first.Data);
        }
        // Avisa que voltou a caber, senão o outro lado fica esperando.
        if (!closed && advertised < Capacity / 4 && Capacity - held >= Capacity / 2) SendState();
        return copied;
    }

    /// <summary>Quantos bytes foram aceitos para envio; zero quando a conexão terminou.</summary>
    public async ValueTask<int> SendAsync(ReadOnlyMemory<byte> data)
    {
        while (true)
        {
            Task wait;
            lock (gate)
            {
                if (closed) return 0;
                var room = SendCapacity - outstanding - unsentBytes;
                if (room > 0)
                {
                    var count = Math.Min(room, data.Length);
                    Queue(data.Span[..count]);
                    Pump();
                    return count;
                }
                wait = (writer ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
            await wait.ConfigureAwait(false);
        }
    }

    private void Queue(ReadOnlySpan<byte> data)
    {
        unsentBytes += data.Length;
        while (data.Length > 0)
        {
            if (tail is null || tail.Length == size)
                unsent.Enqueue(tail = new(ArrayPool<byte>.Shared.Rent(UtpSocket.Header + size), 0));
            var part = Math.Min(size - tail.Length, data.Length);
            data[..part].CopyTo(tail.Data.AsSpan(UtpSocket.Header + tail.Length));
            tail.Length += part;
            data = data[part..];
        }
    }

    public void Dispose() => Dispose(true);

    /// <summary>Encerra dos dois lados. O que ainda não foi enviado é descartado.</summary>
    internal void Dispose(bool tell)
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            if (tell && open)
            {
                Span<byte> packet = stackalloc byte[UtpSocket.Header];
                Write(packet, unsentBytes + outstanding == 0 ? UtpType.Fin : UtpType.Reset, next, SendId);
                owner.Send(packet, Address);
            }
            connected.TrySetException(new SocketException((int)SocketError.ConnectionReset));
            _ = connected.Task.Exception;
            Wake(ref reader);
            Wake(ref writer);
        }
        owner.Remove(this);
    }

    private static void Wake(ref TaskCompletionSource? waiting)
    {
        waiting?.TrySetResult();
        waiting = null;
    }

    /// <summary>Verdadeiro uma vez só, quando quem chegou já provou que existe mandando dados.</summary>
    internal bool TakeAnnounce()
    {
        lock (gate)
        {
            if (!IsIncoming || announced || closed || ready.Count == 0) return false;
            return announced = true;
        }
    }

    // ---- Chegada de pacotes ----------------------------------------------------------------------------------

    /// <summary>Verdadeiro quando passa a dever uma confirmação.</summary>
    internal bool Handle(UtpType type, ReadOnlySpan<byte> header, ReadOnlySpan<byte> selective, ReadOnlySpan<byte> data)
    {
        lock (gate)
        {
            if (closed) return false;
            var now = Now;
            var number = BinaryPrimitives.ReadUInt16BigEndian(header[16..]);
            var acknowledged = BinaryPrimitives.ReadUInt16BigEndian(header[18..]);
            // Um número fora do que foi enviado é de outra conversa, ou de alguém tentando interferir.
            if ((ushort)(next - 1 - acknowledged) > (IsIncoming || open ? flight.Count + 1024 : 0)) return false;
            theirDelay = (uint)now - BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            lastHeard = now;
            remoteWindow = BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
            if (!open)
            {
                if (type != UtpType.State) return false;
                open = true;
                received = (ushort)(number - 1);
                if (repeats == 1) Measure(now - lastSent);
                (repeats, timeouts, lastProgress) = (0, 0, now);
                connected.TrySetResult();
                return false;
            }
            Confirmed(acknowledged, selective, BinaryPrimitives.ReadUInt32BigEndian(header[8..]), type == UtpType.State, now);
            if (type is UtpType.Data or UtpType.Fin) Store(type, number, data);
            Pump();
            if (type == UtpType.State || owes) return false;
            return owes = true;
        }
    }

    private void Store(UtpType type, ushort number, ReadOnlySpan<byte> data)
    {
        var distance = (ushort)(number - received - 1);
        if (distance >= MaxAhead || finished) return;
        if (type == UtpType.Fin) end ??= number;
        if (end is { } last && (short)(number - last) > 0 || ahead.ContainsKey(number)) return;
        // Cheio: descarta e o outro lado repete. O próximo esperado sempre entra, para nunca travar.
        if (distance > 0 && held + data.Length > Capacity || held + data.Length > Capacity + 65536) return;
        var copy = ArrayPool<byte>.Shared.Rent(Math.Max(data.Length, 1));
        data.CopyTo(copy);
        held += data.Length + Overhead;
        ahead[number] = (copy, data.Length);
        while (ahead.Remove((ushort)(received + 1), out var item))
        {
            received++;
            if (item.Length > 0) ready.Enqueue(item);
            else
            {
                held -= Overhead;
                ArrayPool<byte>.Shared.Return(item.Data);
            }
            if (received != end) continue;
            finished = true;
            break;
        }
        if (ready.Count > 0 || finished) Wake(ref reader);
    }

    internal void Acknowledge()
    {
        lock (gate)
            if (!closed && open) SendState();
    }

    private void Confirmed(ushort acknowledged, ReadOnlySpan<byte> selective, uint delay, bool bare, long now)
    {
        if (flight.Count == 0) return;
        var count = (ushort)(acknowledged - flight[0].Number + 1);
        if (count > flight.Count) return;
        var bytes = 0;
        for (var i = 0; i < count; i++)
        {
            bytes += Finish(flight[i], now);
            ArrayPool<byte>.Shared.Return(flight[i].Data);
        }
        flight.RemoveRange(0, count);
        for (var i = 0; i < selective.Length * 8 && i + 1 < flight.Count; i++)
            if ((selective[i / 8] >> (i % 8) & 1) != 0) bytes += Finish(flight[i + 1], now);

        var lost = false;
        if (count == 0 && bare && selective.Length == 0) lost = ++repeats == 3 && flight.Count > 0 && Lose(flight[0], now);
        else if (count > 0) repeats = 0;
        if (selective.Length > 0)
        {
            // Três recebidos depois dele: não está só atrasado, perdeu-se.
            var after = 0;
            for (var i = flight.Count - 1; i >= 0; i--)
                if (flight[i].Done) after++;
                else if (after >= 3) lost |= Lose(flight[i], now);
        }
        if (bytes > 0)
        {
            (timeouts, lastProgress) = (0, now);
            timeout = rtt == 0 ? 1_000_000 : Math.Clamp(rtt + 4 * variation, 500_000, 10_000_000);
            Adjust(bytes, delay, now);
            if (SendCapacity - outstanding - unsentBytes >= size) Wake(ref writer);
        }
        if (!lost || now - lastCut < rtt) return;
        lastCut = now;
        starting = false;
        window = Math.Max(window / 2, 2 * size);
    }

    private int Finish(Packet packet, long now)
    {
        if (packet.Done) return 0;
        packet.Done = true;
        if (!packet.Lost) outstanding -= packet.Length;
        packet.Lost = false;
        // Um pacote repetido não diz qual das cópias foi confirmada.
        if (packet.Sends == 1) Measure(now - packet.SentAt);
        return packet.Length;
    }

    private bool Lose(Packet packet, long now)
    {
        if (packet.Done || packet.Lost || packet.Sends > 1 && now - packet.SentAt < rtt + variation) return false;
        packet.Lost = true;
        outstanding -= packet.Length;
        return true;
    }

    private void Measure(double sample)
    {
        if (rtt == 0) (rtt, variation) = (sample, sample / 2);
        else
        {
            variation += (Math.Abs(rtt - sample) - variation) / 4;
            rtt += (sample - rtt) / 8;
        }
    }

    /// <summary>LEDBAT: cresce enquanto a fila do caminho fica curta e recua quando ela passa de 100 ms.</summary>
    private void Adjust(int bytes, uint delay, long now)
    {
        if (delay == 0) return;
        if (!hasBase) (baseDelay, previousBase, hasBase, baseSince) = (delay, delay, true, now);
        if ((int)(delay - baseDelay) < 0) baseDelay = delay;
        var lowest = (int)(previousBase - baseDelay) < 0 ? previousBase : baseDelay;
        var queueing = Math.Max(0, (int)(delay - lowest));
        // O relógio dos dois lados anda diferente: o mínimo só vale por até dois minutos.
        if (now - baseSince > 60_000_000) (previousBase, baseDelay, baseSince) = (baseDelay, delay, now);
        // Sem usar a janela atual, não há o que concluir sobre uma maior.
        if (outstanding + bytes < window * 0.8 && queueing < Target) return;
        if (starting && queueing < Target / 2) window += bytes;
        else
        {
            starting = false;
            window += Growth * Math.Max(-1, (Target - queueing) / Target) * Math.Min(1, bytes / window);
        }
        window = Math.Clamp(window, 2 * size, SendCapacity);
    }

    // ---- Saída de pacotes ------------------------------------------------------------------------------------

    private void Pump()
    {
        if (!open || closed) return;
        var limit = Math.Min(window, remoteWindow);
        if (outstanding == 0 || outstanding < limit)
            foreach (var packet in flight)
            {
                if (!packet.Lost) continue;
                if (outstanding > 0 && outstanding + packet.Length > limit) return;
                packet.Lost = false;
                Transmit(packet);
            }
        while (unsent.TryPeek(out var packet) && flight.Count < 1024 && (outstanding == 0 || outstanding + packet.Length <= limit))
        {
            unsent.Dequeue();
            if (packet == tail) tail = null;
            unsentBytes -= packet.Length;
            packet.Number = next++;
            if (flight.Count == 0) lastProgress = Now;
            flight.Add(packet);
            Transmit(packet);
        }
    }

    private void Transmit(Packet packet)
    {
        packet.Sends++;
        outstanding += packet.Length;
        Write(packet.Data, UtpType.Data, packet.Number, SendId);
        packet.SentAt = lastSent;
        owner.Send(packet.Data.AsSpan(0, UtpSocket.Header + packet.Length), Address);
        if (ahead.Count == 0) owes = false;
    }

    private void SendSyn()
    {
        repeats++;
        Span<byte> packet = stackalloc byte[UtpSocket.Header];
        Write(packet, UtpType.Syn, 1, ReceiveId);
        next = 2;
        owner.Send(packet, Address);
    }

    private void SendState()
    {
        owes = false;
        Span<byte> packet = stackalloc byte[UtpSocket.Header + 2 + 64];
        packet.Clear();
        Write(packet, UtpType.State, next, SendId);
        var length = UtpSocket.Header;
        if (ahead.Count > 0)
        {
            var bits = packet[(length + 2)..];
            var used = 0;
            foreach (var number in ahead.Keys)
            {
                var bit = (ushort)(number - received - 2);
                if (bit >= bits.Length * 8) continue;
                bits[bit / 8] |= (byte)(1 << bit % 8);
                used = Math.Max(used, bit / 32 * 4 + 4);
            }
            if (used > 0)
            {
                packet[1] = 1;
                packet[length + 1] = (byte)used;
                length += 2 + used;
            }
        }
        owner.Send(packet[..length], Address);
    }

    private void Write(Span<byte> packet, UtpType type, ushort number, ushort id)
    {
        lastSent = Now;
        advertised = Math.Max(0, Capacity - held);
        packet[0] = (byte)((int)type << 4 | 1);
        packet[1] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(packet[2..], id);
        BinaryPrimitives.WriteUInt32BigEndian(packet[4..], (uint)lastSent);
        BinaryPrimitives.WriteUInt32BigEndian(packet[8..], theirDelay);
        BinaryPrimitives.WriteUInt32BigEndian(packet[12..], (uint)advertised);
        BinaryPrimitives.WriteUInt16BigEndian(packet[16..], number);
        BinaryPrimitives.WriteUInt16BigEndian(packet[18..], received);
    }

    internal void Tick()
    {
        var give = false;
        lock (gate)
        {
            if (closed) return;
            var now = Now;
            if (!open)
            {
                if (repeats == 0 || now - lastSent < 1_000_000) return;
                if (repeats < 5) SendSyn();
                else give = true;
            }
            else if (IsIncoming && !announced && now - opened > 15_000_000) give = true;
            else if (flight.Count > 0 && now - lastProgress > timeout)
            {
                // Nada foi confirmado a tempo: recomeça devagar por tudo o que falta.
                if (++timeouts > 6) give = true;
                else
                {
                    foreach (var packet in flight)
                        if (!packet.Done) packet.Lost = true;
                    outstanding = 0;
                    window = 2 * size;
                    starting = false;
                    lastProgress = now;
                    timeout = Math.Min(timeout * 2, 15_000_000);
                    Pump();
                }
            }
            else if (owes) SendState();
            // Mantém aberta a passagem no roteador dos dois lados.
            else if (now - lastSent > 29_000_000) SendState();
        }
        if (give) Dispose();
    }
}

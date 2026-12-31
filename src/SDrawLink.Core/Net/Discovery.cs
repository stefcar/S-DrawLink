using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SDrawLink.Common;
using SDrawLink.Protocol;

namespace SDrawLink.Net;

public enum LinkKind { Cable, WiFi, Other }

public sealed class DiscoveryReply
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int TcpPort { get; set; } = Ports.Tcp;
    public int Version { get; set; }
    public bool Busy { get; set; }
}

/// <summary>Un PC trovato in rete, raggiunto attraverso una specifica interfaccia del Surface.</summary>
public sealed class FoundServer
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required IPAddress Address { get; init; }
    public required int TcpPort { get; init; }
    public required LinkKind Link { get; init; }
    public required string InterfaceName { get; init; }
    public double RttMs { get; init; }
    public bool Busy { get; init; }

    public string LinkLabel => Link switch
    {
        LinkKind.Cable => Lingua.Tr("Cavo"),
        LinkKind.WiFi => "Wi-Fi",
        _ => Lingua.Tr("Rete"),
    };
}

public static class NetUtil
{
    public static LinkKind KindOf(NetworkInterface ni) => ni.NetworkInterfaceType switch
    {
        NetworkInterfaceType.Wireless80211 => LinkKind.WiFi,
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => LinkKind.Cable,
        _ => LinkKind.Other,
    };

    /// <summary>Indirizzi IPv4 attivi con maschera e tipo di interfaccia.</summary>
    public static IEnumerable<(NetworkInterface Ni, IPAddress Addr, IPAddress Mask)> ActiveIPv4()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            IPInterfaceProperties props;
            try { props = ni.GetIPProperties(); } catch { continue; }
            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                yield return (ni, ua.Address, ua.IPv4Mask ?? IPAddress.Parse("255.255.0.0"));
            }
        }
    }

    public static IPAddress Broadcast(IPAddress addr, IPAddress mask)
    {
        byte[] a = addr.GetAddressBytes(), m = mask.GetAddressBytes(), r = new byte[4];
        for (int i = 0; i < 4; i++) r[i] = (byte)(a[i] | ~m[i]);
        return new IPAddress(r);
    }

    /// <summary>Descrive l'interfaccia locale usata per raggiungere un indirizzo (es. "Cavo · Ethernet 3").</summary>
    public static (LinkKind Kind, string Name, long SpeedBps) DescribeLocal(IPAddress local)
    {
        foreach (var (ni, addr, _) in ActiveIPv4())
            if (addr.Equals(local)) return (KindOf(ni), ni.Name, ni.Speed);
        return (LinkKind.Other, "", 0);
    }
}

/// <summary>Lato PC: risponde alle richieste di ricerca del Surface.</summary>
public sealed class DiscoveryResponder : IDisposable
{
    public const string Probe = "PENLINK?";
    private readonly UdpClient _udp;
    private readonly Func<DiscoveryReply> _replyFactory;
    private volatile bool _running = true;

    public DiscoveryResponder(Func<DiscoveryReply> replyFactory)
    {
        _replyFactory = replyFactory;
        _udp = new UdpClient(AddressFamily.InterNetwork);
        _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _udp.Client.Bind(new IPEndPoint(IPAddress.Any, Ports.Discovery));
        new Thread(Loop) { IsBackground = true, Name = "S-DrawLink discovery" }.Start();
    }

    private void Loop()
    {
        while (_running)
        {
            try
            {
                IPEndPoint? from = null;
                byte[] data = _udp.Receive(ref from);
                if (from == null || Encoding.ASCII.GetString(data) != Probe) continue;
                byte[] reply = JsonSerializer.SerializeToUtf8Bytes(_replyFactory());
                _udp.Send(reply, reply.Length, from);
            }
            catch (Exception) when (!_running) { return; } // chiusura del programma: il socket è stato chiuso
            catch (SocketException) { Thread.Sleep(50); }
            catch (ObjectDisposedException) { return; }
            catch (Exception ex) { Log.Warn("Discovery: " + ex.Message); }
        }
    }

    public void Dispose()
    {
        _running = false;
        _udp.Dispose();
    }
}

/// <summary>Lato Surface: cerca i PC con S-DrawLink in esecuzione su tutte le interfacce.</summary>
public static class DiscoveryClient
{
    public static async Task<List<FoundServer>> SearchAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var results = new List<FoundServer>();
        var tasks = new List<Task>();
        var gate = new object();
        byte[] probe = Encoding.ASCII.GetBytes(DiscoveryResponder.Probe);

        foreach (var (ni, addr, mask) in NetUtil.ActiveIPv4())
        {
            var kind = NetUtil.KindOf(ni);
            string niName = ni.Name;
            tasks.Add(Task.Run(async () =>
            {
                using var udp = new UdpClient(new IPEndPoint(addr, 0)) { EnableBroadcast = true };
                double sentAt = Clock.Ms;
                try
                {
                    await udp.SendAsync(probe, probe.Length, new IPEndPoint(NetUtil.Broadcast(addr, mask), Ports.Discovery));
                    await udp.SendAsync(probe, probe.Length, new IPEndPoint(IPAddress.Broadcast, Ports.Discovery));
                }
                catch (Exception ex) { Log.Warn($"Ricerca su {niName}: {ex.Message}"); return; }

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                var seen = new HashSet<string>();
                while (!cts.IsCancellationRequested)
                {
                    UdpReceiveResult r;
                    try { r = await udp.ReceiveAsync(cts.Token); }
                    catch { break; }
                    DiscoveryReply? reply;
                    try { reply = JsonSerializer.Deserialize<DiscoveryReply>(r.Buffer); } catch { continue; }
                    if (reply == null || !seen.Add(reply.Id + r.RemoteEndPoint.Address)) continue;
                    var found = new FoundServer
                    {
                        Id = reply.Id,
                        Name = reply.Name,
                        Address = r.RemoteEndPoint.Address,
                        TcpPort = reply.TcpPort,
                        Link = kind,
                        InterfaceName = niName,
                        RttMs = Clock.Ms - sentAt,
                        Busy = reply.Busy,
                    };
                    lock (gate) results.Add(found);
                }
            }, ct));
        }

        await Task.WhenAll(tasks);
        // Un PC può rispondere da più interfacce: tengo il percorso migliore per ciascuna (PC, tipo di collegamento).
        return results
            .GroupBy(s => (s.Id, s.Link))
            .Select(g => g.OrderBy(s => s.RttMs).First())
            .OrderBy(s => s.Link == LinkKind.Cable ? 0 : 1)
            .ThenBy(s => s.RttMs)
            .ToList();
    }
}

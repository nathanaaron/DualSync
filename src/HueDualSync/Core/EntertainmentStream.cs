using System.Net;
using System.Net.Sockets;
using System.Text;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using Org.BouncyCastle.Utilities.Encoders;

namespace HueDualSync.Core;

/// <summary>
/// DTLS 1.2 (PSK, AES-128-GCM) connection to a bridge's entertainment port (UDP 2100),
/// sending HueStream v2 frames. Works with genuine Hue bridges and diyHue.
/// </summary>
public sealed class EntertainmentStream : IDisposable
{
    public const int Port = 2100;
    public const int MaxChannels = 20;

    private readonly DtlsTransport _dtls;
    private readonly UdpTransport _udp;
    private readonly byte[] _frame;
    private readonly int _channels;
    private byte _sequence;
    private bool _disposed;

    private EntertainmentStream(DtlsTransport dtls, UdpTransport udp, string areaId, int channels)
    {
        _dtls = dtls;
        _udp = udp;
        _channels = Math.Min(channels, MaxChannels);
        _frame = new byte[52 + 7 * _channels];
        Encoding.ASCII.GetBytes("HueStream").CopyTo(_frame, 0);
        _frame[9] = 0x02;   // API version 2.0
        _frame[10] = 0x00;
        // [11] sequence, [12..13] reserved, [14] colour space 0 = RGB, [15] reserved
        var id = Encoding.ASCII.GetBytes(areaId);
        if (id.Length != 36) throw new ArgumentException("Entertainment area id must be a 36-character UUID", nameof(areaId));
        id.CopyTo(_frame, 16);
    }

    /// <summary>Handshake with the bridge. Call after the area has been started over REST.</summary>
    public static EntertainmentStream Connect(string ip, string username, string clientKeyHex, string areaId, int channels, int timeoutMs = 8000)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Connect(new IPEndPoint(IPAddress.Parse(ip), Port));
        var udp = new UdpTransport(socket);
        try
        {
            var client = new HuePskClient(new BcTlsCrypto(new SecureRandom()), username, Hex.Decode(clientKeyHex), timeoutMs);
            var dtls = new DtlsClientProtocol().Connect(client, udp);
            return new EntertainmentStream(dtls, udp, areaId, channels);
        }
        catch
        {
            udp.Close();
            throw;
        }
    }

    /// <summary>Send one frame. <paramref name="rgb"/> holds 0..1 values: 3 per channel, in <paramref name="channelIds"/> order.</summary>
    public void Send(ReadOnlySpan<int> channelIds, ReadOnlySpan<float> rgb)
    {
        if (_disposed) return;
        _frame[11] = _sequence++;
        int o = 52;
        int n = Math.Min(channelIds.Length, _channels);
        for (int i = 0; i < n; i++)
        {
            _frame[o++] = (byte)channelIds[i];
            for (int c = 0; c < 3; c++)
            {
                var v = (ushort)Math.Clamp((int)MathF.Round(rgb[i * 3 + c] * 65535f), 0, 65535);
                _frame[o++] = (byte)(v >> 8);
                _frame[o++] = (byte)v;
            }
        }
        _dtls.Send(_frame, 0, o);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _dtls.Close(); } catch { }
        try { _udp.Close(); } catch { }
    }

    private sealed class HuePskClient(TlsCrypto crypto, string identity, byte[] psk, int handshakeTimeoutMs)
        : PskTlsClient(crypto, new BasicTlsPskIdentity(identity, psk))
    {
        protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();
        protected override int[] GetSupportedCipherSuites() => [CipherSuite.TLS_PSK_WITH_AES_128_GCM_SHA256];
        public override int GetHandshakeTimeoutMillis() => handshakeTimeoutMs;
    }

    private sealed class UdpTransport(Socket socket) : DatagramTransport
    {
        private const int Mtu = 1400;
        public int GetReceiveLimit() => Mtu;
        public int GetSendLimit() => Mtu;

        public int Receive(byte[] buf, int off, int len, int waitMillis) => Receive(buf.AsSpan(off, len), waitMillis);

        public int Receive(Span<byte> buffer, int waitMillis)
        {
            try
            {
                if (!socket.Poll(Math.Max(1, waitMillis) * 1000, SelectMode.SelectRead)) return -1;
                return socket.Receive(buffer);
            }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.TimedOut or SocketError.ConnectionReset)
            {
                return -1; // ICMP port unreachable while the bridge's DTLS server starts up: treat as no data
            }
        }

        public void Send(byte[] buf, int off, int len) => socket.Send(buf, off, len, SocketFlags.None);
        public void Send(ReadOnlySpan<byte> buffer) => socket.Send(buffer);
        public void Close() => socket.Close();
    }
}

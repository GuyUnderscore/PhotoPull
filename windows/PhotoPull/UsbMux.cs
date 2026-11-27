using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace PhotoPull;

/// Apple's Mobile Device service (installed with iTunes or Apple Devices) listens on 127.0.0.1:27015 and
/// speaks "usbmux": ask it to connect to a TCP port on the phone and that socket becomes a tunnel over the cable.
static class UsbMux
{
    const int MuxPort = 27015;

    /// Device IDs of iPhones plugged in by USB. Throws if Apple's service isn't running.
    public static List<int> UsbDevices()
    {
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, MuxPort);
        client.ReceiveTimeout = 5000;
        var s = client.GetStream();
        Send(s, Plist("ListDevices", ""));
        var reply = Receive(s);

        var ids = new List<int>();
        foreach (var part in reply.Split("<string>Attached</string>").Skip(1))
        {
            var m = Regex.Match(part, @"<key>DeviceID</key>\s*<integer>(\d+)</integer>");
            if (m.Success && part.Contains("<string>USB</string>"))
            {
                int id = int.Parse(m.Groups[1].Value);
                if (!ids.Contains(id)) ids.Add(id);
            }
        }
        return ids;
    }

    /// A raw tunnel to `port` on the phone, or null if nothing is listening there (app not open).
    public static TcpClient? Connect(int device, int port)
    {
        var client = new TcpClient();
        try
        {
            client.Connect(IPAddress.Loopback, MuxPort);
            client.ReceiveTimeout = 5000;
            var s = client.GetStream();
            int netPort = (port >> 8) | ((port & 0xFF) << 8);   // usbmux wants network byte order
            Send(s, Plist("Connect", $"<key>DeviceID</key><integer>{device}</integer><key>PortNumber</key><integer>{netPort}</integer>"));
            var reply = Receive(s);
            var number = Regex.Match(reply, @"<key>Number</key>\s*<integer>(\d+)</integer>");
            if (number.Success && number.Groups[1].Value == "0")
            {
                client.NoDelay = true;
                client.ReceiveBufferSize = 4 << 20;
                return client;
            }
        }
        catch { }
        client.Dispose();
        return null;
    }

    static string Plist(string type, string extra) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">" +
        $"<plist version=\"1.0\"><dict><key>MessageType</key><string>{type}</string><key>ClientVersionString</key><string>PhotoPull</string><key>ProgName</key><string>PhotoPull</string>{extra}</dict></plist>";

    static void Send(NetworkStream s, string plist)
    {
        var body = Encoding.UTF8.GetBytes(plist);
        var packet = new byte[16 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(packet, packet.Length);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), 1);    // version
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(8), 8);    // plist message
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(12), 1);   // tag
        body.CopyTo(packet, 16);
        s.Write(packet);
    }

    static string Receive(NetworkStream s)
    {
        var header = new byte[16];
        s.ReadExactly(header);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 16 || length > 1 << 24) throw new IOException("bad usbmux message");
        var body = new byte[length - 16];
        s.ReadExactly(body);
        return Encoding.UTF8.GetString(body);
    }
}

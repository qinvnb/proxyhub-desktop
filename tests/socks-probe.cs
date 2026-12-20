using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace ProxyHub {
    static class SocksProbeTests {
        static void Expect(NetworkStream stream, params byte[] expected) {
            foreach (byte b in expected)
                if (stream.ReadByte() != b) throw new Exception("Unexpected SOCKS5 probe request");
        }

        static void Check(byte[] reply, string error = null, byte version = 5, byte method = 0) {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var server = Task.Run(delegate {
                    using (var peer = listener.AcceptTcpClient()) {
                        peer.ReceiveTimeout = 5000;
                        var s = peer.GetStream();
                        Expect(s, 5, 1, 0);
                        s.WriteByte(version);
                        s.WriteByte(method);
                        if (version == 5 && method == 0) {
                            Expect(s, 5, 3, 0, 1, 0, 0, 0, 0, 0, 0);
                            if (reply != null) {
                                s.Write(reply, 0, reply.Length);
                                peer.Client.Shutdown(SocketShutdown.Send);
                            }
                        }
                        // A null reply deliberately stalls until the probe times out.
                        if (s.ReadByte() != -1) throw new Exception("Unexpected data after UDP negotiation");
                    }
                });
                Exception failure = null;
                try { SocksProbe.Verify(port); }
                catch (InvalidOperationException e) { failure = e; }
                catch (TimeoutException e) { failure = e; }
                if (!server.Wait(6000)) throw new Exception("Mock SOCKS5 server did not exit");
                if (error == null && failure != null) throw new Exception("Valid SOCKS5 response rejected", failure);
                if (error != null && (failure == null || !failure.Message.Contains(error)))
                    throw new Exception("Expected SOCKS5 failure containing " + error, failure);
            } finally { listener.Stop(); }
        }

        public static void Run() {
            foreach (var port in new[] { 0, 65536 }) {
                try { SocksProbe.Verify(port); throw new Exception("Invalid proxy port accepted"); }
                catch (ArgumentOutOfRangeException) { }
            }
            Check(new byte[] {5,0,0,1,127,0,0,1,0x12,0x34});
            Check(new byte[] {5,0,0,4}.Concat(IPAddress.IPv6Loopback.GetAddressBytes()).Concat(new byte[] {0,1}).ToArray());
            Check(new byte[] {5,0,0,3,3,97,46,98,1,0});
            Check(null, "协议", 4);
            Check(null, "免认证", 5, 255);
            Check(new byte[] {5,7,0,1}, "返回码 7");
            Check(new byte[] {5,0,1,1}, "应答头");
            Check(new byte[] {5,0,0,2}, "地址类型");
            Check(new byte[] {5,0,0,3,0}, "域名");
            Check(new byte[] {5,0,0,3,4,97,46,98}, "不完整");
            Check(new byte[] {5,0,0,4,0,0,0}, "不完整");
            Check(new byte[] {5,0,0,1,127,0,0,1,0}, "不完整");
            Check(new byte[] {5,0,0,1,127,0,0,1,0,0}, "端口");
            Check(null, "超时");
            Console.WriteLine("PASS SOCKS5 local negotiation, UDP ASSOCIATE, invalid frames and timeout");
        }
    }
}

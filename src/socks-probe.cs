using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ProxyHub {
    // Probe only the local control socket. Never resolve or contact the returned
    // relay. Closing the TCP socket releases the temporary UDP association.
    static class SocksProbe {
        const int BudgetMs = 2000;

        static int Remaining(Stopwatch timer) {
            long left = BudgetMs - timer.ElapsedMilliseconds;
            if (left <= 0) throw new TimeoutException("本机 SOCKS5 握手超时。");
            return (int)left;
        }

        static byte[] Read(NetworkStream stream, int count, Stopwatch timer) {
            var data = new byte[count];
            int offset = 0;
            while (offset < count) {
                // A fragmented response must share one deadline, even if the
                // peer keeps sending a single byte just before each timeout.
                stream.ReadTimeout = Remaining(timer);
                int n = stream.Read(data, offset, count - offset);
                if (n == 0) throw new InvalidOperationException("SOCKS5 应答不完整，代理提前关闭了连接。");
                offset += n;
            }
            return data;
        }

        static void Handshake(NetworkStream stream, Stopwatch timer) {
            var greeting = new byte[] { 5, 1, 0 };
            stream.WriteTimeout = Remaining(timer);
            stream.Write(greeting, 0, greeting.Length);
            var method = Read(stream, 2, timer);
            if (method[0] != 5) throw new InvalidOperationException("该端口未返回 SOCKS5 应答，请检查代理协议。");
            if (method[1] != 0) throw new InvalidOperationException("代理不接受免认证 SOCKS5 连接。");

            var request = new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 };
            stream.WriteTimeout = Remaining(timer);
            stream.Write(request, 0, request.Length);
            var header = Read(stream, 4, timer);
            if (header[0] != 5 || header[2] != 0)
                throw new InvalidOperationException("SOCKS5 UDP 应答头无效。");
            if (header[1] != 0)
                throw new InvalidOperationException("代理拒绝 UDP ASSOCIATE 请求，返回码 " + header[1] + "。");

            switch (header[3]) {
                case 1: Read(stream, 4, timer); break;
                case 4: Read(stream, 16, timer); break;
                case 3:
                    int size = Read(stream, 1, timer)[0];
                    if (size == 0 || Uri.CheckHostName(Encoding.ASCII.GetString(Read(stream, size, timer))) == UriHostNameType.Unknown)
                        throw new InvalidOperationException("SOCKS5 UDP 中继域名无效。");
                    break;
                default: throw new InvalidOperationException("SOCKS5 UDP 中继地址类型无效。");
            }
            var port = Read(stream, 2, timer);
            if (port[0] == 0 && port[1] == 0)
                throw new InvalidOperationException("SOCKS5 UDP 中继端口不能为 0。");
        }

        public static void Verify(int port) {Verify(port,false);}
        internal static void Verify(int port,bool sky) {
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException("port", "代理端口应在 1 到 65535 之间。");
            var timer = Stopwatch.StartNew();
            using (var client = new TcpClient(AddressFamily.InterNetwork)) {
                try {
                    var pending = client.BeginConnect(sky?IPAddress.Parse(Settings.SkyAddress):IPAddress.Loopback, port, null, null);
                    using (var wait = pending.AsyncWaitHandle) {
                        if (!wait.WaitOne(Remaining(timer))) throw new TimeoutException("连接本机 SOCKS5 代理超时。");
                        client.EndConnect(pending);
                    }
                    Handshake(client.GetStream(), timer);
                } catch (SocketException ex) {
                    throw new InvalidOperationException("无法连接本机 SOCKS5 端口 " + port + "，请检查代理是否运行。", ex);
                } catch (IOException ex) {
                    var socketError = ex.GetBaseException() as SocketException;
                    if (socketError != null && socketError.SocketErrorCode == SocketError.TimedOut)
                        throw new TimeoutException("本机 SOCKS5 握手超时。", ex);
                    throw new InvalidOperationException("本机 SOCKS5 握手中断，请检查端口和代理协议。", ex);
                }
            }
        }
    }
}

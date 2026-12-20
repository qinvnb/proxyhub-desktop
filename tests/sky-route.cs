using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ProxyHub {
    // Local SOCKS5 peers echo data. No driver, real Skydive process, or public
    // endpoint is used. A different byte identifies each upstream.
    static class SkyRouteTests {
        static void Assert(bool test,string reason) {
            if(!test)throw new Exception("Skydive: "+reason);
        }
        static byte[] Read(Stream s,int len) {
            byte[] data=new byte[len];
            for(int pos=0;pos<len;) {
                int n=s.Read(data,pos,len-pos);
                if(n==0)throw new EndOfStreamException();
                pos+=n;
            }
            return data;
        }
        static void Send(Stream s,params byte[] data){s.Write(data,0,data.Length);}
        sealed class Upstream : IDisposable {
            readonly TcpListener tcp=new TcpListener(IPAddress.Loopback,0);
            readonly UdpClient udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
            readonly byte marker;
            readonly int udpPort;
            public int Port {get{return ((IPEndPoint)tcp.LocalEndpoint).Port;}}
            public Upstream(byte id) {
                marker=id;
                udpPort=((IPEndPoint)udp.Client.LocalEndPoint).Port;
                tcp.Start();
                Task.Run(async delegate {
                    try {
                        for(;;) {
                            var c=await tcp.AcceptTcpClientAsync();
                            ThreadPool.QueueUserWorkItem(Answer,c);
                        }
                    } catch(ObjectDisposedException){} catch(SocketException){} catch(InvalidOperationException){}
                });
                Task.Run(async delegate {
                    try {
                        for(;;) {
                            var frame=await udp.ReceiveAsync();
                            if(frame.Buffer.Length<11)continue;
                            frame.Buffer[frame.Buffer.Length-1]=marker;
                            await udp.SendAsync(frame.Buffer,frame.Buffer.Length,frame.RemoteEndPoint);
                        }
                    } catch(ObjectDisposedException){} catch(SocketException){}
                });
            }
            void Answer(object client) {
                using(var c=(TcpClient)client)try {
                    c.ReceiveTimeout=4000;
                    var s=c.GetStream();
                    var hello=Read(s,2);
                    Read(s,hello[1]);Send(s,5,0);
                    var cmd=Read(s,4);
                    int len=cmd[3]==1?4:cmd[3]==4?16:Read(s,1)[0];
                    Read(s,len+2);
                    Send(s,5,0,0,1,127,0,0,1,(byte)(udpPort>>8),(byte)udpPort);
                    if(cmd[1]==3){s.ReadByte();return;}
                    if(s.ReadByte()==65)s.WriteByte(marker);
                } catch(IOException){} catch(SocketException){} catch(ObjectDisposedException){}
            }
            public void Dispose(){tcp.Stop();udp.Close();}
        }
        static int Exchange(int port,bool datagram) {
            using(var c=new TcpClient(Settings.SkyAddress,port)) {
                c.ReceiveTimeout=4000;
                var s=c.GetStream();
                Send(s,5,1,0);
                Assert(Read(s,2)[1]==0,"method");
                if(datagram)Send(s,5,3,0,1,0,0,0,0,0,0);
                else Send(s,5,1,0,1,203,0,113,45,1,187);
                var response=Read(s,10);
                Assert(response[1]==0 && response[3]==1,"association");
                if(!datagram){s.WriteByte(65);return s.ReadByte();}
                using(var u=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))) {
                    var frame=new byte[]{0,0,0,1,203,0,113,45,1,187,65};
                    u.Client.ReceiveTimeout=4000;
                    u.Send(frame,frame.Length,new IPEndPoint(IPAddress.Parse(Settings.SkyAddress),port));
                    IPEndPoint peer=null;
                    var data=u.Receive(ref peer);
                    Assert(data.Length>=11 && peer.Port==port && IPAddress.IsLoopback(peer.Address),"datagram source");
                    return data[data.Length-1];
                }
            }
        }
        internal static void Run() {
            using(var a=new Upstream(21))using(var b=new Upstream(22))using(var c=new Upstream(23))
            using(var core=new Engine()) {
                var cfg=new Settings {Port=25741,Ports=new[]{a.Port,b.Port,c.Port},
                    Protocols=new[]{"socks5","socks5","socks5"},Rules="@Skydive.exe Clash\n@tests.exe REJECT",
                    TestUrl="http://test.invalid/ok"};
                var folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"core");
                Assert(!cfg.Config().Contains(Settings.SkyAddress),"ordinary startup has no extra listener");
                core.Start(folder,cfg);
                int pid=core.PrepareSky(cfg);
                Assert(Peer.OwnsEntry(pid,cfg.Port) && !Peer.OwnsEntry(pid+1,cfg.Port),"verify entry owner");
                Assert(Exchange(cfg.Port,false)==22,"TCP process rule");
                Console.WriteLine("PASS named Skydive loopback and real SOCKS5 TCP routing");
                Assert(Exchange(cfg.Port,true)==22,"UDP process rule");
                Console.WriteLine("PASS managed UDP datagram round trip");
                cfg.Mode=4;cfg.Preferred=2;
                core.Reload(cfg);
                Assert(Exchange(cfg.Port,false)==23,"locked proxy after reload");
                core.ReleaseSky(cfg);
                Assert(!Peer.OwnsEntry(pid,cfg.Port),"release dedicated listener");
                SocksProbe.Verify(cfg.Port);
                Console.WriteLine("PASS mode change and release without closing shared entry");
            }
        }
    }
}

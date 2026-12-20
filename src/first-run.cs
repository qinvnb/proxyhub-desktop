using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace ProxyHub {
    // Only called before the first settings.json exists. Never rewrite a saved port.
    static class FirstRun {
        public static Settings Defaults() {
            return Choose(CanBind,Peer.ListenerName);
        }

        // The mixed listener needs both protocols. Bind briefly without listening or
        // connecting to the current owner. Engine.Start still checks for late conflicts.
        internal static bool CanBind(int port) {
            try {
                var address=new IPEndPoint(IPAddress.Loopback,port);
                using(var tcp=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
                using(var udp=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp)) {
                    tcp.ExclusiveAddressUse=udp.ExclusiveAddressUse=true;
                    tcp.Bind(address);
                    udp.Bind(address);
                    return true;
                }
            } catch(SocketException){return false;}
              catch(System.Security.SecurityException){return false;}
        }

        internal static Settings Choose(Func<int,bool> available,Func<int,string> owner) {
            var s=new Settings();
            if(!available(s.Port)) {
                int entry=Enumerable.Range(17890,20).FirstOrDefault(available);
                if(entry==0)return s; // Show the existing port-busy UI rather than fail startup.
                int old=s.Port;
                s.Port=entry;
                s.StartupNote=old+" 不可用，入口改用 "+entry+"。请核对上游端口。";
                if(String.Equals(owner(old),"phantom.exe",StringComparison.OrdinalIgnoreCase))
                    s.Ports[0]=old;
            }

            // Some installations use Phantom on 7890 and Clash Verge on 7891.
            // Never send Phantom traffic to a port positively identified as Clash.
            const int clashPort=7891;
            if(String.Equals(owner(clashPort),"verge-mihomo.exe",StringComparison.OrdinalIgnoreCase)) {
                if(s.Ports[0]==clashPort) {
                    int spare=Enumerable.Range(7901,10).FirstOrDefault(p=>!s.Ports.Contains(p) && available(p));
                    if(spare==0)return s;
                    s.Ports[0]=spare;
                }
                s.Ports[1]=clashPort;
                s.StartupNote="入口 "+s.Port+"，Phantom "+s.Ports[0]+"，Clash "+clashPort+"。请核对端口。";
            }
            return s;
        }
    }
}

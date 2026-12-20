using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace ProxyHub {
    static class FirstRunTests {
        static void Check(bool ok,string label) {
            if(!ok)throw new Exception(label);
            Console.WriteLine("PASS "+label);
        }
        public static void Run() {
            var existing=new Settings();
            var s=FirstRun.Choose(p=>true,p=>null);
            Check(Settings.Encode(existing)==Settings.Encode(s) && s.StartupNote==null,
                "first run preserves defaults on an idle host");
            Func<int,string> owners=p=>p==7890?"Phantom.exe":p==7891?"VERGE-MIHOMO.EXE":null;
            s=FirstRun.Choose(p=>p!=7890 && p!=7891,owners);
            Check(s.Port==17890 && s.Ports.SequenceEqual(new[]{7890,7891,7903}) &&
                s.Protocols.SequenceEqual(existing.Protocols) && s.StartupNote!=null &&
                !Settings.Encode(s).Contains("StartupNote") && s.Config().Contains("\"mixed-port\":17890"),
                "first run leaves Phantom and Clash in place and does not save the notice");
            s=FirstRun.Choose(p=>p!=7890 && p!=17890,p=>p==7890?"something-else":null);
            Check(s.Port==17891 && s.Ports.SequenceEqual(existing.Ports),
                "skip a busy alternate entry without adopting an unknown listener");
            s=FirstRun.Choose(p=>p!=7890 && p!=7891,p=>p==7891?"verge-mihomo.exe":null);
            Check(s.Port==17890 && s.Ports[0]!=7890 && s.Ports[0]!=7891 && s.Ports[1]==7891,
                "missing listener identity never assigns 7890 to Phantom");
            s=FirstRun.Choose(p=>false,owners);
            Check(s.Port==Settings.DefaultPort && s.Ports.SequenceEqual(existing.Ports),
                "exhausted alternate entries retain normal port-busy handling");
            var listener=new TcpListener(IPAddress.Loopback,0);
            try {
                listener.Start();
                int port=((IPEndPoint)listener.LocalEndpoint).Port;
                using(var current=Process.GetCurrentProcess())
                    Check(!FirstRun.CanBind(port) && String.Equals(Peer.ListenerName(port),
                        current.ProcessName+".exe",StringComparison.OrdinalIgnoreCase),
                        "identify a loopback listener by its owning process");
            } finally {listener.Stop();}
            using(var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))) {
                int port=((IPEndPoint)udp.Client.LocalEndPoint).Port;
                Check(!FirstRun.CanBind(port),"avoid an entry with UDP already in use");
            }
        }
    }
}

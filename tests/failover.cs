using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ProxyHub {
    partial class Tests {
        // One tunnel, no client-side retry or redirect handler.
        static string SendOnce(int port,string host,string method) {
            using(var socket=new TcpClient("127.0.0.1",port)) {
                socket.ReceiveTimeout=6500;
                var stream=socket.GetStream();
                var open=Encoding.ASCII.GetBytes("CONNECT "+host+" HTTP/1.1\r\nHost: "+host+"\r\n\r\n");
                stream.Write(open,0,open.Length);
                var reader=new StreamReader(stream,Encoding.ASCII);
                if(!reader.ReadLine().Contains("200"))throw new IOException("CONNECT failed");
                while(!String.IsNullOrEmpty(reader.ReadLine())) {}
                var body=method=="POST"?"one":"";
                var data=Encoding.ASCII.GetBytes(method+" / HTTP/1.1\r\nHost: "+host+
                    "\r\nConnection: close\r\nContent-Length: "+body.Length+"\r\n\r\n"+body);
                stream.Write(data,0,data.Length);
                return reader.ReadLine();
            }
        }
        static void CheckFailover(Settings original,Engine e,Stub a,Stub b,Stub c) {
            var cfg=original.Copy();
            cfg.Rules="once.invalid Phantom";
            var smart=e.Smart;
            var resolve=smart.Resolve;
            var clock=smart.Now;
            smart.Now=()=>DateTime.UtcNow;
            e.ClearCache();
            e.Reload(cfg);
            using(var sample=new ManualResetEventSlim())
            using(e.WatchTraffic((up,down)=>{if(up>=0 && down>=0)sample.Set();}))
                Check(sample.Wait(5000),"live named-pipe traffic sample");
            Func<int> hits=()=>a.Deliveries+b.Deliveries+c.Deliveries;
            a.RejectConnect=true;
            Check(SendOnce(cfg.Port,"bad.once.invalid:80","POST").Contains("204") &&
                hits()==1 && a.Deliveries==0,"failed CONNECT switches before a single POST");
            a.RejectConnect=false;
            e.Test(cfg);
            Check(SendOnce(cfg.Port,"bad.once.invalid:80","GET").Contains("204") &&
                hits()==2 && a.Deliveries==0,"healthy probes do not cancel domain cooldown");
            Check(SendOnce(cfg.Port,"other.once.invalid:80","POST").Contains("204") &&
                a.Deliveries==1 && hits()==3,"domain cooldown leaves other hosts untouched");
            a.ConnectDelay=1800;
            Check(SendOnce(cfg.Port,"slow.once.invalid:80","GET").Contains("204"),"slow tunnel uses alternate");
            Thread.Sleep(1150);
            Check(hits()==4 && a.Deliveries==1 && smart.SnapshotEvents().Any(x=>x.Host=="slow.once.invalid"),
                "800ms stagger sends no GET on late tunnel");
            a.ConnectDelay=0;
            a.Reply="HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            Check(SendOnce(cfg.Port,"gateway.once.invalid:80","POST").Contains("503") &&
                hits()==5 && a.Deliveries==2,"gateway failure is returned without repeating POST");
            a.Reply=null;
            Check(SendOnce(cfg.Port,"gateway.once.invalid:80","GET").Contains("204") &&
                hits()==6 && a.Deliveries==2,"only next request changes upstream after gateway error");
            Check(e.Read().TrippedCount>0 && e.Read().FailoverCount>0,"cooldown and switch counters");
            smart.ResetCircuits();
            Check(e.Read().TrippedCount==0,"manual reset of all circuits");
            using(var origin=new Stub()) {
                cfg.Rules=""; cfg.DirectTimeout=1400;
                e.Reload(cfg);
                smart.Resolve=async host=>{await Task.Delay(650);return new[]{IPAddress.Loopback};};
                Check(SendOnce(cfg.Port,"direct.once.invalid:"+origin.Port,"POST").Contains("204"),"delayed direct lookup");
                Thread.Sleep(850);
                Check(hits()==7 && origin.Deliveries==0,"direct/proxy race transmits only on winner");
                int n=e.Read().Cached;
                cfg.Mode=2;e.Reload(cfg);
                Check(n>0 && e.Read().Cached==n,"retain decisions across mode changes");
            }
            using(var client=new TcpClient("127.0.0.1",smart.Port)) {
                client.ReceiveTimeout=1500;
                var stream=client.GetStream();
                bool denied=false;
                try { stream.Write(new byte[]{5,1,0},0,3);denied=stream.ReadByte()==-1; }
                catch(IOException) {denied=true;}
                Check(denied,"adapter refuses untrusted callers");
            }
            cfg.Mode=0;
            cfg.Rules="once.invalid Phantom";
            e.Reload(cfg);
            e.ClearCache();
            a.Reply="HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n";
            Check(SendOnce(cfg.Port,"get.once.invalid:80","GET").Contains("502") && hits()==8,
                "no replay of GET after gateway response");
            a.Reply=null;
            var now=DateTime.UtcNow;
            smart.Now=()=>now;
            now=now.AddMinutes(3);
            a.Reply="HTTP/1.1 504 Gateway Timeout\r\nContent-Length: 0\r\n\r\n";
            Check(SendOnce(cfg.Port,"get.once.invalid:80","GET").Contains("504") && hits()==9 &&
                smart.SnapshotCircuits().Any(x=>x.Host=="get.once.invalid" && x.Strikes==2 && x.RemainingSeconds==300),
                "repeat failure extends domain cooldown to five minutes");
            a.Reply="\x15\x03\x03\x00\x02\x02\x28\n";
            Check(SendOnce(cfg.Port,"alert.once.invalid:443","GET").StartsWith("\x15") && hits()==10 &&
                smart.SnapshotCircuits().Any(x=>x.Host=="alert.once.invalid"),
                "visible fatal TLS alert remains unmodified and is not replayed");
            a.Reply=null;
            a.Delay=4750;
            var late=Task.Run(()=>SendOnce(cfg.Port,"late.once.invalid:80","POST"));
            Check(SpinWait.SpinUntil(()=>smart.SnapshotCircuits().Any(x=>x.Host=="late.once.invalid"),5100),
                "post-send stall defers future connections without retry");
            Check(late.Result.Contains("204") && hits()==11 &&
                !smart.SnapshotCircuits().Any(x=>x.Host=="late.once.invalid"),"late success clears cooldown with only one POST");
            a.Delay=25;
            e.ClearCache();
            smart.Resolve=resolve;smart.Now=clock;
            e.Reload(original);
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace ProxyHub {
    static class RelayTests {
        static void Assert(bool ok,string why) {
            if(!ok)throw new Exception("Process relay: "+why);
        }
        static void Reject(string name,int port) {
            try {ProcessRelay.Validate(name,port,17890);}
            catch(ArgumentException) {return;}
            throw new Exception("Accepted an invalid process or port: "+name+" "+port);
        }
        sealed class FakeCore : IRelaySession {
            public bool closed;
            public int polls;
            public byte Activity(){Interlocked.Increment(ref polls);return 7;}
            public void Dispose(){closed=true;}
        }
        static void PipeTest(bool fail,bool disconnect) {
            var fake=new FakeCore();
            var token=Guid.NewGuid().ToString("N");
            int pid;
            using(var self=Process.GetCurrentProcess())pid=self.Id;
            Task client;
            using(var server=new NamedPipeServerStream("ProxyHub-Relay-"+token,PipeDirection.InOut,1,
                PipeTransmissionMode.Byte,PipeOptions.Asynchronous)) {
                client=Task.Run(delegate {
                    try {
                        ProcessRelay.Serve(token,pid,delegate {
                            if(fail)throw new InvalidOperationException("测试中继未就绪");
                            return fake;
                        });
                    } catch(IOException) {if(!disconnect)throw;}
                });
                bool ok=false;
                try {
                    ProcessRelay.WaitReady(server,pid,4000);
                    ok=true;
                } catch(InvalidOperationException ex) {
                    Assert(fail && ex.Message=="测试中继未就绪","startup error forwarding");
                }
                Assert(ok!=fail,"ready acknowledgement");
                if(ok && !disconnect) {
                    bool denied=false;
                    try { Peer.RequireServer(server.SafePipeHandle,pid+1); } catch(IOException) {denied=true;}
                    Assert(denied,"reject a mismatched pipe owner");
                    var signal=new byte[1];
                    var reply=server.ReadAsync(signal,0,1);
                    Assert(reply.Wait(4000) && reply.Result==1 && signal[0]==7,"activity while waiting for stop");
                    Thread.Sleep(900);
                    Assert(fake.polls==1,"stop sampling after all three activity flags");
                    server.WriteByte(0);
                    var ack=server.ReadAsync(signal,0,1);
                    Assert(ack.Wait(4000) && ack.Result==1 && signal[0]==0,"stop acknowledgement");
                }
            }
            Assert(client.Wait(4000) && (fail || fake.closed),"helper cleanup on stop or parent EOF");
        }
        internal static void Run() {
#if PROXYHUB_PORTABLE
            Assert(Program.DataDirectory()==Path.Combine(System.Windows.Forms.Application.StartupPath,"data"),"portable settings directory");
#endif
            ProcessRelay.Validate("Skydive.exe",7890,17890);
            foreach(var name in new[]{"*", "*.exe","foo.exe;bar.exe","foo.exe\n","foo/bar.exe","foo","..",null,
                                      "phantom.exe","svchost.exe","Proxy-Hub-Desktop.exe","verge-mihomo.exe"})Reject(name,7890);
            foreach(int p in new[]{0,65536,34010,34011,17890})Reject("Skydive.exe",p);
            string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"relay-test-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string file=Path.Combine(dir,"process-proxy.json");
            try {
                using(var r=new ProcessRelay(dir))Assert(!r.Running && r.Name=="Skydive.exe" && r.Port==7890,"clean defaults");
                File.WriteAllText(file,"{\"Name\":\"example.exe\",\"Port\":2080,\"Enabled\":true}");
                using(var r=new ProcessRelay(dir))Assert(!r.Running && r.Name=="example.exe" && r.Port==2080,"never opt-in on load");
                File.WriteAllText(file,"{\"Name\":\"*.exe\"}");
                using(var r=new ProcessRelay(dir))Assert(!r.Running && r.Name=="Skydive.exe","invalid persisted target");
                File.WriteAllText(file,"{\"Name\":\"other.exe\",\"Port\":7890,\"ViaHub\":true,\"AutoStart\":true}");
                using(var r=new ProcessRelay(dir))Assert(!r.TakeStartup(),"no auto start for other processes");
                File.WriteAllText(file,"{\"ViaHub\":true,\"AutoStart\":true}");
                using(var r=new ProcessRelay(dir))Assert(!r.TakeStartup(),"no auto start with incomplete profile");
                using(var r=new ProcessRelay(dir))r.SavePreferences("Skydive.exe",7890,7890,true,true);
                using(var r=new ProcessRelay(dir)) {
                    Assert(r.ViaHub && r.Port==7890 && !r.Running && r.TakeStartup() && !r.TakeStartup(),"one attempt per launch");
                    bool mismatch=false;
                    try {ProcessRelay.ValidatePath(r.Name,r.Port,17890,true,true);}catch(ArgumentException){mismatch=true;}
                    Assert(mismatch,"no silently changed auto destination");
                    r.SavePreferences(r.Name,r.Port,7890,true,false);
                }
                using(var r=new ProcessRelay(dir))Assert(r.ViaHub && !r.TakeStartup(),"manual managed mode stays manual");
                Console.WriteLine("PASS startup opt-in, scope, entry mismatch and single attempt");
                using(var r=new ProcessRelay(dir)) {
                    File.Delete(file);
                    Directory.CreateDirectory(file);
                    try {
                        r.Remember("Sample.exe",10400);
                        Assert(r.SessionOnly && r.Port==10400 && r.Name=="Sample.exe","read-only preferences must not stop session");
                    } finally {Directory.Delete(file);}
                    Assert(Directory.GetFiles(dir).Length==0,"cleanup on failed preference replacement");
                    File.WriteAllText(file+".new","untouched");
                    r.Remember("Skydive.exe",7890);
                    Assert(!r.SessionOnly && File.ReadAllText(file).Contains("Skydive.exe"),"save after path is writable");
                    Assert(File.ReadAllText(file+".new")=="untouched","ignore preexisting staging path");
                    File.Delete(file+".new");
                }
                Console.WriteLine("PASS unavailable preferences, session fallback and next successful save");
            } finally {File.Delete(file);Directory.Delete(dir);}
            PipeTest(false,false);
            PipeTest(false,true);
            PipeTest(true,false);
            Console.WriteLine("PASS relay isolation, validation, startup errors, stop and parent exit");
            if(typeof(RelayCore).Assembly.GetManifestResourceInfo("relay.sha256")!=null) {
                Assert(RelayCore.Available,"missing native artifacts");
                using(var core=new RelayCore())core.Configure("Skydive.exe",7890);
                Console.WriteLine("PASS native x64 component, SOCKS5 config and process rule (driver not started)");
            } else Assert(!RelayCore.Available,"unverified component unexpectedly enabled");
        }
    }
}

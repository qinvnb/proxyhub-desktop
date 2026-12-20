using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace ProxyHub {
    interface IRelaySession : IDisposable {
        byte Activity();
    }
    // A single local rule. The named Skydive session uses the verified child;
    // independent rules still connect directly to a separate SOCKS5 upstream.
    sealed class ProcessRelay : IDisposable {
        public sealed class Rule {
            public string Name="Skydive.exe";
            public int Port=7890;
            public bool ViaHub;
            public bool AutoStart;
        }
        const string Prefix="ProxyHub-Relay-";
        internal const string Argument="--process-relay";
        readonly string file;
        readonly object gate=new object();
        volatile Rule rule=new Rule();
        volatile Task ended;
        volatile int activity;
        volatile bool stopping;
        internal bool SessionOnly {get;private set;}
        NamedPipeServerStream pipe;
        bool disposed;

        public string Name {get{return rule.Name;}}
        public int Port {get{return rule.Port;}}
        public bool ViaHub {get{return rule.ViaHub;}}
        public bool AutoStart {get{return rule.AutoStart;}}
        bool startupAttempted;
        internal bool TakeStartup() {
            if(startupAttempted || !AutoStart || Running)return false;
            startupAttempted=true;
            return true;
        }
        public bool Running { get{var end=ended;return end!=null && !end.IsCompleted;} }
        public string Status {
            get {
                if(!Running)return "未启用";
                if(stopping)return "正在关闭中继…";
                int seen=activity;
                return seen==0?"已启动，等待该进程新建连接。":
                    "本次已匹配 "+((seen&3)==3?"TCP 和 UDP":(seen&1)!=0?"TCP":"UDP")+
                    ((seen&4)!=0?"，已收到回传数据。":"，暂未观察到回传数据。");
            }
        }
        public static bool Available {get{return RelayCore.Available;}}
        internal ProcessRelay(string home) {
            file=Path.Combine(home,"process-proxy.json");
            if(File.Exists(file)) {
                try {
                    var json=File.ReadAllText(file);
                    var saved=Settings.Decode<Rule>(json);
                    if(saved!=null) {
                        Validate(saved.Name,saved.Port,0);
                        if(saved.ViaHub || saved.AutoStart) {
                            var fields=Settings.Decode<System.Collections.Generic.Dictionary<string,object>>(json);
                            if(!fields.ContainsKey("Name") || !fields.ContainsKey("Port") ||
                               !fields.ContainsKey("ViaHub") || !(fields["ViaHub"] is bool) ||
                               (saved.AutoStart && (!fields.ContainsKey("AutoStart") || !(fields["AutoStart"] is bool))))return;
                            ValidatePath(saved.Name,saved.Port,saved.Port,saved.ViaHub,saved.AutoStart);
                        }
                        rule=saved;
                    }
                } catch(Exception) { /* Invalid preferences never enable redirection. */ }
            }
        }
        internal static void ValidatePath(string name,int port,int entry,bool viaHub,bool automatic) {
            Validate(name,port,viaHub?0:entry);
            if(automatic && !viaHub)throw new ArgumentException("仅支持自动开启托管的 Skydive 转发。");
            if(viaHub && (!String.Equals(name,"Skydive.exe",StringComparison.OrdinalIgnoreCase) || port!=entry))
                throw new ArgumentException("托管规则仅适用于 Skydive.exe，端口须与当前统一入口一致。");
        }
        internal void SavePreferences(string name,int port,int entry,bool viaHub,bool automatic) {
            ValidatePath(name,port,entry,viaHub,automatic);
            lock(gate) {
                if(Running && (name!=Name || port!=Port || viaHub!=ViaHub))
                    throw new InvalidOperationException("请先停止转发再修改目标。");
                var next=new Rule{Name=name,Port=port,ViaHub=viaHub,AutoStart=automatic};
                Settings.Save(file,next);
                rule=next;SessionOnly=false;
                startupAttempted=true;
            }
        }

        public static void Validate(string name,int port,int entryPort) {
            if(name==null || !Regex.IsMatch(name,@"\A[A-Za-z0-9_][A-Za-z0-9_.+-]{0,119}\.[Ee][Xx][Ee]\z"))
                throw new ArgumentException("请填写单个可执行文件名，例如 Skydive.exe。不支持路径、空格或通配符。");
            foreach(string blocked in new[]{"proxy-hub-desktop.exe","phantom.exe","verge-mihomo.exe","mihomo.exe",
                "clash-verge.exe","v2rayN.exe","xray.exe","sing-box.exe","svchost.exe","services.exe",
                Path.GetFileName(Assembly.GetExecutingAssembly().Location)}) {
                if(String.Equals(name,blocked,StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("不能接管代理自身、代理核心或共享系统服务。");
            }
            if(port<1 || port>65535 || port==34010 || port==34011 || port==entryPort)
                throw new ArgumentException("请选择独立的 SOCKS5 上游端口，避开统一入口和中继端口 34010、34011。");
        }

        [DllImport("kernel32.dll")]
        static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out int pid);
        // A random, single-use control pipe, checked against both actual process
        // IDs. The helper never reads configuration or executable paths from IPC.
        internal static void WaitReady(NamedPipeServerStream server,int pid,int timeoutMs) {
            var accept=server.BeginWaitForConnection(null,null);
            if(!accept.AsyncWaitHandle.WaitOne(timeoutMs))throw new TimeoutException("等待进程代理响应超时。");
            server.EndWaitForConnection(accept);
            int actual;
            if(!GetNamedPipeClientProcessId(server.SafePipeHandle,out actual) || actual!=pid)
                throw new IOException("进程代理身份不匹配。");
            var reply=new byte[1024];
            var task=server.ReadAsync(reply,0,reply.Length);
            if(!task.Wait(timeoutMs))throw new TimeoutException("中继启动超时，已取消启用。");
            if(task.Result==0)throw new IOException("代理进程意外退出，请检查组件和系统权限。");
            if(reply[0]!=1)throw new InvalidOperationException(Encoding.UTF8.GetString(reply,1,task.Result-1));
        }
        public void Start(string name,int port,int entryPort,int corePid=0,bool automatic=false) {
            lock(gate) {
                if(disposed)throw new ObjectDisposedException("ProxyHub");
                if(Running)throw new InvalidOperationException("请先停止正在运行的进程代理。");
                Cleanup();
                bool sky=corePid>0;
                ValidatePath(name,port,entryPort,sky,automatic);
                if(sky && !Peer.OwnsEntry(corePid,port))throw new IOException("托管入口已变更，转发已取消。");
                if(String.Equals(name,Peer.ListenerName(port),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("目标程序正在监听代理端口，已取消以避免循环。");
                using(var check=new RelayCore())check.Verify();
                SocksProbe.Verify(port,sky);
                string token=Guid.NewGuid().ToString("N");
                var server=new NamedPipeServerStream(Prefix+token,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
                try {
                    int id;
                    using(var me=Process.GetCurrentProcess())id=me.Id;
                    var info=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                        Argument+" "+token+" "+id+" "+port+" "+name+(sky?" "+corePid:"")) {
                        UseShellExecute=true, Verb="runas", WorkingDirectory=Environment.SystemDirectory,
                        WindowStyle=ProcessWindowStyle.Hidden
                    };
                    using(var worker=Process.Start(info)) {
                        if(worker==null)throw new InvalidOperationException("无法启动进程代理。");
                        WaitReady(server,worker.Id,12000);
                    }
                    Remember(name,port,sky,automatic);
                    startupAttempted=true;
                    ended=Observe(server);
                    pipe=server;
                } catch(Win32Exception ex) {
                    server.Dispose();
                    if(ex.NativeErrorCode==1223)throw new InvalidOperationException("已取消管理员授权，进程代理未启动。");
                    throw;
                } catch {server.Dispose();throw;}
            }
        }
        // Preferences are optional. Failure here must not cancel a working relay.
        internal void Remember(string name,int port,bool viaHub=false,bool automatic=false) {
            rule=new Rule {Name=name,Port=port,ViaHub=viaHub,AutoStart=automatic};
            SessionOnly=true;
            try {
                Settings.Save(file,rule);
                SessionOnly=false;
            } catch(UnauthorizedAccessException) { }
              catch(System.Security.SecurityException) { }
              catch(IOException) { }
        }
        async Task Observe(Stream connection) {
            var signal=new byte[1];
            try {
                while(await connection.ReadAsync(signal,0,1).ConfigureAwait(false)>0 && signal[0]!=0)
                    activity|=signal[0]&7;
            } catch(IOException) { }
              catch(ObjectDisposedException) { }
        }
        void Cleanup() {
            if(pipe!=null)pipe.Dispose();
            pipe=null;ended=null;activity=0;stopping=false;
        }
        public void Stop() {
            lock(gate) {
                try {
                    if(Running && !stopping) {
                        pipe.WriteByte(0);
                        stopping=true;
                    }
                    if(Running && !ended.Wait(10000))throw new TimeoutException("中继仍在退出，请稍后确认。");
                } catch(IOException) { /* Child already exited. */ }
                if(!Running)Cleanup();
            }
        }
        public void Dispose() {
            lock(gate) {
                disposed=true;
                // EOF is the shutdown signal even if the parent crashes.
                Cleanup();
            }
        }

        internal static void Serve(string token,int parent,Func<IRelaySession> activate,Func<bool> valid=null) {
            using(var client=new NamedPipeClientStream(".",Prefix+token,PipeDirection.InOut,
                PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)) {
                client.Connect(3500);
                Peer.RequireServer(client.SafePipeHandle,parent);
                // The command line alone does not establish who owns the control pipe.
                if(!String.Equals(Peer.ImagePath(parent),Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("控制进程与进程代理的程序路径不匹配。");
                IRelaySession active;
                try {
                    active=activate();
                } catch(Exception ex) {
                    var error=Encoding.UTF8.GetBytes("\0"+ex.Message);
                    client.Write(error,0,Math.Min(error.Length,1024));
                    return;
                }
                using(active) {
                    client.WriteByte(1);
                    var stop=client.ReadAsync(new byte[1],0,1);
                    byte seen=0;
                    int checks=0;
                    while(!stop.Wait(seen==7?(valid==null?Timeout.Infinite:1500):400)) {
                        if(valid!=null && (seen==7 || ++checks>=4)) {
                            if(!valid())break;
                            checks=0;
                        }
                        if(seen==7)continue;
                        byte next=(byte)(seen|(active.Activity()&7));
                        if(next==seen)continue;
                        seen=next;
                        client.WriteByte(seen);
                    }
                }
                client.WriteByte(0);
            }
        }

        internal static int Worker(string[] args) {
            int parent,port,corePid=0;
            bool sky=args.Length==6;
            if((args.Length!=5 && !sky) || !Regex.IsMatch(args[1],@"\A[0-9a-f]{32}\z") ||
               !int.TryParse(args[2],out parent) || parent<=0 || !int.TryParse(args[3],out port))return 2;
            if(sky && (!int.TryParse(args[5],out corePid) || corePid<=0))return 2;
            try {
                ValidatePath(args[4],port,sky?port:0,sky,false);
                using(var principal=WindowsIdentity.GetCurrent()) {
                    if(!new WindowsPrincipal(principal).IsInRole(WindowsBuiltInRole.Administrator))return 3;
                }
                bool first;
                using(var one=new Mutex(true,@"Local\ProxyHub-ProcessRelay",out first)) {
                    Serve(args[1],parent,delegate {
                        if(!first)throw new InvalidOperationException("另一个进程代理正在运行。");
                        if(sky && !Peer.OwnsEntry(corePid,port))throw new IOException("统一入口未就绪或已被占用。");
                        SocksProbe.Verify(port,sky);
                        var core=new RelayCore();
                        try {core.Start(args[4],port,sky);return core;}
                        catch {core.Dispose();throw;}
                    },sky?(Func<bool>)(()=>Peer.OwnsEntry(corePid,port)):null);
                }
                return 0;
            } catch(Exception){return 1;}
        }
    }
}

using System;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace ProxyHub {
    // Only the private child belongs to the job. Closing the last handle also stops it on a crash.
    sealed class ChildJob : IDisposable {
        [DllImport("kernel32.dll")] static extern IntPtr CreateJobObject(IntPtr attr, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job,int info,IntPtr data,uint size);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        IntPtr handle = CreateJobObject(IntPtr.Zero,null);
        public void Attach(Process p) {
            int bytes = IntPtr.Size == 8 ? 144 : 112;
            IntPtr buf = Marshal.AllocHGlobal(bytes);
            try {
                Marshal.Copy(new byte[bytes],0,buf,bytes);
                Marshal.WriteInt32(buf,16,0x2000);
                if (!SetInformationJobObject(handle,9,buf,(uint)bytes) || !AssignProcessToJobObject(handle,p.Handle))
                    throw new Exception("无法隔离 Mihomo 子进程。");
            } finally { Marshal.FreeHGlobal(buf); }
        }
        public void Dispose() { if(handle != IntPtr.Zero) CloseHandle(handle); handle = IntPtr.Zero; }
    }

    public sealed class State {
        internal string ServiceNote;
        internal bool HasTraffic;
        public int[] Delay = {-1,-1,-1};
        public string[] Preferred = new string[3];
        public string Fast;
        public long Up,Down;
        public int Connections;
        public long DirectBytes,DirectCount,FallbackCount,CacheHits,Probes;
        public int Cached,TrippedCount;
        public long FailoverCount;
    }

    sealed class PortBusyException : IOException {
        internal PortBusyException(int port) : base("端口 "+port+" 已被占用或受限。请修改占用它的客户端端口，释放后将自动重试。") {}
    }
    public sealed partial class Engine : IDisposable {
        public static readonly string Binary = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"Clash Verge\verge-mihomo.exe");
        readonly string pipe = "proxy-hub-" + Guid.NewGuid().ToString("N");
        readonly ChildJob job = new ChildJob();
        Process child;
        bool disposed;
        volatile bool skyEnabled;
        internal bool SkyEnabled {get{return skyEnabled;}}
        readonly object reloadGate=new object();
        internal volatile SmartRoute Smart;
        internal string ServiceDirectory;
        public void ClearCache(){var adapter=Smart;if(adapter!=null)adapter.Clear();}
        public bool Running {
            get {
                var process=child;
                try {return Smart!=null && process!=null && !process.HasExited;}
                catch(InvalidOperationException){return false;}
            }
        }
        internal static bool PortAvailable(int port) {
            return FirstRun.CanBind(port);
        }
        public void Start(string folder, Settings settings) {
            settings.Config();
            if (!File.Exists(Binary)) throw new Exception("找不到 Clash Verge 安装目录中的 verge-mihomo.exe。");
            Directory.CreateDirectory(folder);
            if(!PortAvailable(settings.Port)) throw new PortBusyException(settings.Port);
            Smart=new SmartRoute(settings,ServiceDirectory);
            ConfigureService(settings);
            string json=settings.Config(Smart.Port,false,Smart.AuthToken);
            var info = new ProcessStartInfo(Binary, "-d \"" + folder + "\" -ext-ctl-pipe \\\\.\\pipe\\" + pipe +
                " -config " + Convert.ToBase64String(Encoding.UTF8.GetBytes(json))) {
                UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=folder
            };
            child = Process.Start(info);
            Smart.CoreId=child.Id;
            try {
                job.Attach(child);
                for (int i=0; i<35 && Running; i++) {
                    try {
                        Request("GET","/version",null,200);
                        using (var tcp = new TcpClient()) {
                            tcp.Connect(IPAddress.Loopback,settings.Port);
                            tcp.ReceiveTimeout=1000;
                            var stream=tcp.GetStream();
                            stream.Write(new byte[]{5,1,0},0,3);
                            if (stream.ReadByte()==5 && stream.ReadByte()==0) return;
                        }
                    } catch (Exception) { Thread.Sleep(80); }
                }
                throw new Exception("Mihomo 启动失败，未能验证控制管道和混合端口。");
            } catch { Dispose(); throw; }
        }
        // HTTP/1.0 with connection close keeps replies bounded and avoids a TCP management listener.
        string RequestRaw(string verb, string path, string body=null,int timeout=2500) {
            var adapter=Smart;
            if(adapter==null)throw new ObjectDisposedException("Engine");
            using (var s = new NamedPipeClientStream(".",pipe,PipeDirection.InOut,PipeOptions.Asynchronous,
                System.Security.Principal.TokenImpersonationLevel.Identification)) {
                s.Connect(timeout);
                Peer.RequireServer(s.SafePipeHandle,adapter.CoreId);
                using (var timer = new Timer(_ => s.Dispose(),null,timeout,Timeout.Infinite)) {
                    byte[] data = Encoding.UTF8.GetBytes(body ?? "");
                    byte[] header = Encoding.ASCII.GetBytes(verb+" "+path+" HTTP/1.0\r\nHost: localhost\r\nConnection: close\r\nContent-Type: application/json\r\nContent-Length: "+data.Length+"\r\n\r\n");
                    s.Write(header,0,header.Length);
                    if(data.Length>0) s.Write(data,0,data.Length);
                    using (var reader = new StreamReader(s,Encoding.UTF8,false,8192)) {
                        string status = reader.ReadLine();
                        if(status==null || status.Length<12 || !status.StartsWith("HTTP/1."))
                            throw new IOException("Mihomo 控制管道未返回有效响应。");
                        string line;
                        while ((line=reader.ReadLine())!=null && line.Length>0) {}
                        string response=reader.ReadToEnd();
                        if(status[9]!='2') {
                            string note="";
                            if(path.StartsWith("/configs")) {
                                // Never echo a core error containing the submitted configuration.
                                string lower=response.ToLowerInvariant();
                                if(lower.Contains("already in use") || lower.Contains("bind:"))note="，请检查端口占用";
                                else if(lower.Contains("not found"))note="，请检查规则的目标线路";
                                else if(lower.Contains("rule"))note="，请检查分流规则";
                                else if(lower.Contains("proxy"))note="，请检查上游配置";
                                else if(lower.Contains("timeout"))note="，应用配置超时";
                            }
                            throw new IOException("Mihomo 未接受请求 "+path.Split('?')[0]+" (HTTP "+status.Substring(9,3)+")"+note);
                        }
                        return response;
                    }
                }
            }
        }
        Map Request(string verb, string path, string body=null,int timeout=2500) {
            string json = RequestRaw(verb, path, body, timeout);
            return String.IsNullOrWhiteSpace(json) ? new Map() : Settings.Decode<Map>(json);
        }
        internal static bool TryParseConnections(string json, out long up, out long down, out int count) {
            up = 0; down = 0; count = 0;
            if (String.IsNullOrEmpty(json)) return false;
            bool gotUp = false, gotDown = false, gotConns = false;
            int i = 0, len = json.Length, depth = 0;
            while (i < len) {
                char ch = json[i];
                if (ch == '{') { depth++; i++; continue; }
                if (ch == '}') { depth--; i++; continue; }
                if (ch == '"') {
                    int keyStart = i + 1;
                    i = SkipJsonString(json, i);
                    if (i < 0) return false;
                    int keyLen = i - 1 - keyStart;
                    if (depth == 1) {
                        int p = i;
                        while (p < len && char.IsWhiteSpace(json[p])) p++;
                        if (p < len && json[p] == ':') {
                            p++;
                            while (p < len && char.IsWhiteSpace(json[p])) p++;
                            if (keyLen == 11 && String.CompareOrdinal(json, keyStart, "uploadTotal", 0, 11) == 0) {
                                if (!TryReadJsonLong(json, ref p, out up)) return false;
                                gotUp = true; i = p; continue;
                            }
                            if (keyLen == 13 && String.CompareOrdinal(json, keyStart, "downloadTotal", 0, 13) == 0) {
                                if (!TryReadJsonLong(json, ref p, out down)) return false;
                                gotDown = true; i = p; continue;
                            }
                            if (keyLen == 11 && String.CompareOrdinal(json, keyStart, "connections", 0, 11) == 0) {
                                if (p + 4 <= len && String.CompareOrdinal(json, p, "null", 0, 4) == 0) {
                                    count = 0; gotConns = true; i = p + 4; continue;
                                }
                                if (p < len && json[p] == '[') {
                                    if (!TryCountJsonArrayObjects(json, ref p, out count)) return false;
                                    gotConns = true; i = p; continue;
                                }
                                return false;
                            }
                        }
                    }
                    continue;
                }
                i++;
            }
            return gotUp && gotDown && gotConns;
        }
        static int SkipJsonString(string s, int quoteIndex) {
            int i = quoteIndex + 1, len = s.Length;
            while (i < len) {
                char c = s[i++];
                if (c == '\\') { if (i >= len) return -1; i++; }
                else if (c == '"') return i;
            }
            return -1;
        }
        static bool TryReadJsonLong(string s, ref int pos, out long val) {
            val = 0;
            int len = s.Length;
            if (pos >= len) return false;
            bool neg = false;
            if (s[pos] == '-') { neg = true; pos++; }
            if (pos >= len || s[pos] < '0' || s[pos] > '9') return false;
            long acc = 0;
            while (pos < len && s[pos] >= '0' && s[pos] <= '9') {
                acc = acc * 10 + (s[pos] - '0');
                pos++;
            }
            val = neg ? -acc : acc;
            return true;
        }
        static bool TryCountJsonArrayObjects(string s, ref int pos, out int count) {
            count = 0;
            int len = s.Length;
            if (pos >= len || s[pos] != '[') return false;
            pos++;
            int arrDepth = 1, objDepth = 0;
            while (pos < len) {
                char c = s[pos];
                if (c == '"') {
                    pos = SkipJsonString(s, pos);
                    if (pos < 0) return false;
                    continue;
                }
                if (c == '{') {
                    if (arrDepth == 1 && objDepth == 0) count++;
                    objDepth++;
                } else if (c == '}') {
                    objDepth--;
                    if (objDepth < 0) return false;
                } else if (c == '[') {
                    arrDepth++;
                } else if (c == ']') {
                    arrDepth--;
                    pos++;
                    if (arrDepth == 0) return objDepth == 0;
                    continue;
                }
                pos++;
            }
            return false;
        }
        void LoadRoutes(Settings settings,bool sky) {
            if(Smart==null)throw new ObjectDisposedException("Engine");
            Request("PUT","/configs?force=true",Settings.Encode(new {payload=settings.Config(Smart.Port,sky,Smart.AuthToken)}),6000);
            skyEnabled=sky;
            Smart.Configure(settings);
            ConfigureService(settings);
        }
        public void Reload(Settings settings) {
            lock(reloadGate)LoadRoutes(settings,skyEnabled);
        }
        internal int PrepareSky(Settings settings) {
            lock(reloadGate) {
                if(!Running)throw new InvalidOperationException("请等待统一入口就绪。");
                int pid=child.Id;
                if(!skyEnabled)LoadRoutes(settings,true);
                try {
                    for(int i=0;i<30 && Running;i++) {
                        if(Peer.OwnsEntry(pid,settings.Port)) {
                            SocksProbe.Verify(settings.Port,true);
                            return pid;
                        }
                        Thread.Sleep(50);
                    }
                    throw new IOException("当前内核未能独占 Skydive 入口，请检查本机端口。");
                } catch {
                    if(Running)LoadRoutes(settings,false);
                    throw;
                }
            }
        }
        internal void ReleaseSky(Settings settings) {
            lock(reloadGate)if(skyEnabled && Running)LoadRoutes(settings,false);
        }
        public void Test(Settings settings) {
            Parallel.For(0, Settings.Names.Length, i => {
                int delay = 0;
                try {
                    string raw = RequestRaw("GET","/proxies/"+Settings.Names[i]+"/delay?timeout=5000&url="+Uri.EscapeDataString(settings.TestUrl),null,7000);
                    object val;
                    if (!String.IsNullOrWhiteSpace(raw) && Settings.Decode<Map>(raw).TryGetValue("delay", out val))
                        delay = Convert.ToInt32(val);
                } catch(IOException) {
                    delay = 0; // A failed upstream test also creates a zero-delay sample.
                }
                if (Smart != null) Smart.ReportHealth(i, delay);
            });
        }
        // Go through the same HTTP proxy endpoint as a user application.
        // The controller's delay API only tests the outbound, bypassing the entry and its rules.
        public int CheckEntry(Settings settings) {
            if(!Running) throw new InvalidOperationException("代理核心未运行");
            var request=(HttpWebRequest)WebRequest.Create(settings.TestUrl);
            request.Proxy=new WebProxy("http://127.0.0.1:"+settings.Port,false);
            request.AllowAutoRedirect=false;
            request.KeepAlive=false;
            request.Timeout=9000;
            request.ReadWriteTimeout=9000;
            request.ConnectionGroupName=Guid.NewGuid().ToString("N");
            try {
                using(var response=(HttpWebResponse)request.GetResponse()) return (int)response.StatusCode;
            } catch(WebException err) {
                using(var response=err.Response as HttpWebResponse) {
                    if(response!=null) return (int)response.StatusCode;
                    throw;
                }
            }
        }
        // HTTP/1.0 avoids chunk framing on the newline-delimited traffic stream.
        internal IDisposable WatchTraffic(Action<long,long> sample) {
            var adapter=Smart;
            if(adapter==null)throw new ObjectDisposedException("Engine");
            int pid=adapter.CoreId;
            var channel=new NamedPipeClientStream(".",pipe,PipeDirection.InOut,PipeOptions.Asynchronous,
                System.Security.Principal.TokenImpersonationLevel.Identification);
            Task.Run(delegate {
                try {
                    using(channel) {
                        channel.Connect(2000);
                        Peer.RequireServer(channel.SafePipeHandle,pid);
                        var request=Encoding.ASCII.GetBytes("GET /traffic HTTP/1.0\r\nHost: localhost\r\nConnection: close\r\n\r\n");
                        channel.Write(request,0,request.Length);
                        using(var reader=new StreamReader(channel)) {
                            string line=reader.ReadLine();
                            if(line==null || !line.StartsWith("HTTP/1.") || !line.Contains(" 200 "))return;
                            while(!String.IsNullOrEmpty(reader.ReadLine())) {}
                            while((line=reader.ReadLine())!=null) {
                                if(!line.StartsWith("{"))continue;
                                var rates=Settings.Decode<Dictionary<string,long>>(line);
                                long up,down;
                                if(rates.TryGetValue("up",out up) && rates.TryGetValue("down",out down))
                                    sample(up,down);
                            }
                        }
                    }
                } catch(Exception) { /* On disconnect the dashboard uses its periodic counters. */ }
            });
            return channel;
        }
        public State Read() {return Read(true);}
        internal State Read(bool includeTraffic) {
            var result = new State();
            // Traffic counters, legacy failover and service attribution share one lazy snapshot per poll.
            var sample=BeginSample();
            var connTask = includeTraffic ? Task.Run(() => RequestRaw("GET","/connections")) : null;
            var snapshot=new Lazy<RouteRow[]>(()=>Connections(sample,connTask==null?null:connTask.GetAwaiter().GetResult()));
            try {
                ReadRoutes(result,sample,snapshot);
            } catch {
                if(connTask!=null)connTask.ContinueWith(t=>{var ignored=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
                throw;
            }
            if(connTask!=null) {
                ReadTraffic(result,connTask.GetAwaiter().GetResult());
                result.HasTraffic=true;
            }
            if(sample.Adapter==Smart && sample.Config==routing) {
                sample.Adapter.Update(result);
                Maintain(result.Fast,sample,snapshot);
            }
            return result;
        }
        void ReadRoutes(State result,ExitSample sample,Lazy<RouteRow[]> snapshot) {
            var nodes = (Map)Request("GET","/proxies")["proxies"];
            for(int i=0;i<3;i++) {
                string key=Settings.Names[i];
                var node=(Map)nodes[key];
                var history=(System.Collections.IList)node["history"];
                if(history.Count>0) result.Delay[i]=Convert.ToInt32(((Map)history[history.Count-1])["delay"]);
                result.Preferred[i]=(string)((Map)nodes["Prefer"+key])["now"];
            }
            result.Fast=(string)((Map)nodes["Fast"])["now"];
            lock(reloadGate) {
                if(sample.Adapter!=Smart || sample.Config!=routing)return;
                if(routing.Managed(Services.Ag))result.ServiceNote=ServiceNote();
                if(nodes.ContainsKey(AgRoute.Group)) {
                    try {
                        CheckService((string)((Map)nodes[AgRoute.Group])["now"],snapshot);
                        result.ServiceNote=ServiceNote();
                    } catch(Exception) {result.ServiceNote="Antigravity 诊断暂不可用，将在下次刷新重试。";}
                }
            }
        }
        static void ReadTraffic(State result,string connJson) {
            if(!TryParseConnections(connJson, out result.Up, out result.Down, out result.Connections)) {
                var stats=String.IsNullOrWhiteSpace(connJson) ? new Map() : Settings.Decode<Map>(connJson);
                result.Up=Convert.ToInt64(stats["uploadTotal"]);
                result.Down=Convert.ToInt64(stats["downloadTotal"]);
                result.Connections=stats["connections"]==null?0:((System.Collections.IList)stats["connections"]).Count;
            }
        }
        public void Dispose() {
            SmartRoute adapter;
            Process process;
            lock(reloadGate)lock(exitGate) {
                if(disposed)return;
                disposed=true;
                adapter=Smart;
                Smart=null;
                process=child;
                child=null;
            }
            if(adapter!=null)adapter.Dispose();
            if (process!=null) {
                try { if (!process.HasExited) process.Kill(); process.WaitForExit(1500); }
                catch (InvalidOperationException) {}
                finally { process.Dispose(); job.Dispose(); }
            } else job.Dispose();
        }
    }
}

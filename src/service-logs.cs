using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Text.RegularExpressions;

namespace ProxyHub {
    // Never read chat databases or request traces. Discard the text after classification.
    sealed class ServiceLogs {
        readonly Dictionary<string,DiagnosticTail> tails=new Dictionary<string,DiagnosticTail>(StringComparer.OrdinalIgnoreCase);
        readonly int id;
        readonly string root;
        readonly bool codex;
        DateTime scan;
        internal ServiceLogs(int service,bool codexDesktop=false) {
            id=service;codex=codexDesktop;
            root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),codex?"Codex":Services.Names[id],"logs");
            Refresh();
        }
        void Refresh() {
            scan=DateTime.UtcNow.AddSeconds(60);
            try {
                var files=new List<string>();
                if(id==Services.Ag)files.Add(Path.Combine(root,"language_server.log"));
                else {
                    files.Add(Path.Combine(root,"main.log"));
                    if(id==Services.Gpt)DesktopFiles(files);
                    if(id==Services.Cursor && Directory.Exists(root)) {
                        string session=Directory.EnumerateDirectories(root).Where(x=>Regex.IsMatch(Path.GetFileName(x),@"^\d{8}T\d{6}$"))
                            .OrderByDescending(x=>x).FirstOrDefault();
                        if(session!=null) {
                            files.Add(Path.Combine(session,"main.log"));
                            foreach(var win in Directory.EnumerateDirectories(session,"window*").Take(8)) {
                                files.Add(Path.Combine(win,"renderer.log"));
                                files.Add(Path.Combine(win,"exthost","anysphere.cursor-always-local","Cursor Structured Logs.log"));
                            }
                        }
                    }
                }
                foreach(string old in tails.Keys.Except(files).ToList())tails.Remove(old);
                foreach(string file in files)if(!tails.ContainsKey(file))tails.Add(file,new DiagnosticTail(file));
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        internal static IEnumerable<string> DesktopPackages(string packages,bool codex) {
            if(!Directory.Exists(packages))yield break;
            // Keep the family separator. CodexPrimaryRuntime packages are not desktop clients.
            var patterns=codex?new[]{"OpenAI.Codex_*"}:new[]{"OpenAI.ChatGPT_*","OpenAI.ChatGPT-Desktop_*"};
            foreach(string pattern in patterns)
                foreach(string app in Directory.EnumerateDirectories(packages,pattern).Take(3))yield return app;
        }
        void DesktopFiles(List<string> files) {
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string packages=Path.Combine(local,"Packages");
            string name=codex?"Codex":"ChatGPT";
            var folders=new List<string>{local};
            foreach(string app in DesktopPackages(packages,codex)) {
                files.Add(Path.Combine(app,@"LocalCache\Roaming",name,@"logs\main.log"));
                folders.Insert(0,Path.Combine(app,@"LocalCache\Local"));
            }
            if(!codex)return;
            // The unpackaged path can be an alias for the MSIX folder. Tail only one copy.
            foreach(var folder in folders) {
                var day=Path.Combine(folder,@"Codex\Logs",DateTime.Now.ToString(@"yyyy\\MM\\dd",CultureInfo.InvariantCulture));
                if(!Directory.Exists(day))continue;
                var desktop=Directory.EnumerateFiles(day,"codex-desktop-*.log")
                    .OrderByDescending(File.GetLastWriteTimeUtc).Take(4).ToArray();
                if(desktop.Length==0)continue;
                files.AddRange(desktop);break;
            }
        }
        internal Signal Read(DateTime since) {
            if(DateTime.UtcNow>=scan)Refresh();
            Signal signal=Signal.None;
            foreach(var tail in tails.Values)tail.Read(line=>{
                var value=Classify(id,line,since);
                if(value!=Signal.None && (signal==Signal.None || signal==Signal.Started || value==Signal.Region))signal=value;
            });
            return signal;
        }
        static Regex Pattern(string pattern) {
            return new Regex(pattern,RegexOptions.Compiled|RegexOptions.CultureInvariant);
        }
        static readonly Regex stamp=Pattern(@"^\d{4}-\d\d-\d\d[ T]\d\d:\d\d:\d\d(?:[.,]\d{1,9})?(?:[Zz]|[+-]\d\d:?\d\d)?(?=\s|\[)");
        static readonly Regex level=Pattern(@"\[(info|warn|warning|error)\]");
        static readonly Regex sensitive=Pattern(@"\b(prompt|messages|authorization|cookie|requestbody|responsebody|user input)\b");
        static readonly Regex operation=Pattern(@"\b(streamunifiedchat|streamchat|generation|chat completion|streamgeneratecontent|getavailablemodels|available models|listmodels|model list|models|api2\.cursor\.sh|api3\.cursor\.sh|api\.anthropic\.com|api\.openai\.com)\b");
        static readonly Regex quota=Pattern(@"\b(429|resource_exhausted|rate limit|quota exceeded|insufficient_quota)\b");
        static readonly Regex account=Pattern(@"\b(401|unauthenticated|invalid token|sign in required|subscription required)\b");
        static readonly Regex region=Pattern(@"location is not supported|location_not_eligible|not available in your region|unsupported_country_region_territory");
        static readonly Regex denied=Pattern(@"\b(403|permission_denied|forbidden)\b");
        static readonly Regex network=Pattern(@"\b(err_connection_reset|err_tunnel_connection_failed|etimedout|econnreset|enotfound|err_connection_timed_out)\b");
        static readonly Regex models=Pattern(@"\b(available models|model list)\s*[:=]\s*(\[\s*\]|0\b|empty\b)|\bno models available\b");
        static readonly Regex success=Pattern(@"\b(generation|streamunifiedchat|streamchat|chat completion) (succeeded|completed successfully)\s*$");
        internal static Signal Classify(int id,string line,DateTime since) {
            if(line.Length>4096)return Signal.None;
            if(id==Services.Ag) {
                switch(AgLog.Classify(line,since)) {
                    case AgLog.Event.Region:return Signal.Region;
                    case AgLog.Event.License:return Signal.License;
                    case AgLog.Event.Generation:return Signal.Started;
                }
                return Signal.None;
            }
            var time=stamp.Match(line);
            DateTimeOffset when;
            if(!time.Success || !DateTimeOffset.TryParse(time.Value.Replace(',','.'),CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,out when) || since.ToUniversalTime()-when.UtcDateTime>TimeSpan.FromSeconds(1) ||
                when.UtcDateTime>DateTime.UtcNow.AddMinutes(1))return Signal.None;
            var msg=line.ToLowerInvariant();
            if(!level.IsMatch(msg) ||
                sensitive.IsMatch(msg))return Signal.None;
            if(!operation.IsMatch(msg))return Signal.None;
            if(quota.IsMatch(msg))return Signal.Quota;
            if(account.IsMatch(msg))return Signal.Account;
            if(region.IsMatch(msg))return Signal.Region;
            if(denied.IsMatch(msg))return Signal.Account;
            if(network.IsMatch(msg))return Signal.Network;
            if(id==Services.Cursor && models.IsMatch(msg))return Signal.Models;
            if(msg.Contains("[info]") && success.IsMatch(msg))return Signal.Success;
            return Signal.None;
        }
    }

    sealed partial class ServiceBook {
        internal DateTime ObservedSince(int id) {
            lock(gate)return slots[id].Since.ToLocalTime();
        }
        internal void ObserveSignal(int id,Signal signal,RouteRow[] rows,bool codex=false,DateTime? since=null) {
            lock(gate) {
                if(closed || !cfg.Managed(id) || (since.HasValue && since.Value.ToUniversalTime()!=slots[id].Since))return;
                var related=rows.Where(r=>Services.Owns(id,r.Target) && r.Chain.Split(' ').Contains("Service"+id) &&
                    (id==Services.Ag?r.IsAg:Services.OwnsProcess(id,r.Process)) &&
                    (id!=Services.Gpt || codex==String.Equals(r.Process,"codex.exe",StringComparison.OrdinalIgnoreCase))).ToArray();
                int index=history.Active[id];
                if(index<0 || related.Length==0 || related.Any(r=>r.Index!=index)) {
                    slots[id].Note="反馈无法归属，未换线";return;
                }
                Feedback(id,index,signal);
            }
        }
    }
    public sealed partial class Engine {
        int maintaining;
        void Maintain(string fast,ExitSample sample,Lazy<RouteRow[]> snapshot) {
            if(Interlocked.CompareExchange(ref maintaining,1,0)!=0)return;
            var adapter=sample.Adapter;
            SmartRoute.Observe(Task.Run(delegate {
                try {
                    if(adapter!=Smart || sample.Config!=routing)return;
                    adapter.Book.Tick(fast);
#if !PROXYHUB_TESTS
                    CheckServiceLogs(sample,snapshot);
#endif
                    adapter.Book.Flush();
                } finally {Interlocked.Exchange(ref maintaining,0);}
            }));
        }
#if !PROXYHUB_TESTS
        readonly ServiceLogs[] logs=new ServiceLogs[Services.Git+1];
        void CheckServiceLogs(ExitSample sample,Lazy<RouteRow[]> snapshot) {
            var adapter=sample.Adapter;
            var settings=sample.Config;
            for(int source=0;source<logs.Length;source++) {
                if(settings!=routing || adapter!=Smart)return;
                bool codex=source==Services.Git;
                int id=codex?Services.Gpt:source;
                if(!settings.Managed(id) || !settings.ServiceDiagnostics){logs[source]=null;continue;}
                try {
                    if(logs[source]==null)logs[source]=new ServiceLogs(id,codex);
                    var since=adapter.Book.ObservedSince(id);
                    var signal=logs[source].Read(since);
                    if(signal==Signal.None)continue;
                    var rows=snapshot.Value;
                    if(IsPublished(sample))adapter.Book.ObserveSignal(id,signal,rows,codex,since);
                } catch(Exception) { /* Missing diagnostics cannot disable another service. */ }
            }
        }
#endif
    }
}

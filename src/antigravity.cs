using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Threading.Tasks;

namespace ProxyHub {
    // Read only newly completed diagnostic lines. Never keep the original text.
    sealed class AgLog {
        internal enum Event { None, Generation, Region, License }
        readonly DiagnosticTail tail;
        internal bool Available {get{return tail.Available;}}
        internal AgLog(string file) {tail=new DiagnosticTail(file);}
        static readonly Regex Header=new Regex(@"^(?:ERROR: logging before google\.Init: )?[IWE](\d{4} \d\d:\d\d:\d\d)\.\d+ +\d+ ([a-z_]+\.go):\d+\] ",RegexOptions.CultureInvariant);
        internal static Event Classify(string line,DateTime since) {
            Match match=Header.Match(line);
            if(!match.Success)return Event.None;
            DateTime when;
            if(!DateTime.TryParseExact(DateTime.Now.Year+match.Groups[1].Value,"yyyyMMdd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out when))return Event.None;
            if(when>DateTime.Now.AddDays(1))when=when.AddYears(-1);
            if(when.AddSeconds(1)<=since || when>DateTime.Now.AddSeconds(5))return Event.None;
            string file=match.Groups[2].Value;
            if(file=="http_helpers.go" && line.Contains(".googleapis.com/v1internal:streamGenerateContent"))return Event.Generation;
            if(file=="errorreport.go" && line.Contains("] agent executor error:") &&
                (line.Contains("HTTP 400") || line.Contains("HTTP 403")) &&
                (line.Contains("User location is not supported") || line.Contains("location is not eligible") ||
                 line.Contains("LOCATION_NOT_ELIGIBLE")))return Event.Region;
            if(file=="aicode_fallback.go" && line.Contains("fetch_config failed") && line.Contains("code 403") &&
                line.Contains("location is not eligible"))return Event.License;
            return Event.None;
        }
        internal Event Read(DateTime since) {
            Event result=Event.None;
            tail.Read(line=>{
                var value=Classify(line,since);
                if(value!=Event.None && result!=Event.Region)result=value;
            });
            return result;
        }
    }

    sealed class DiagnosticTail {
        readonly string path;
        long offset;
        DateTime created;
        internal bool Available {get;private set;}
        internal DiagnosticTail(string file) {path=file;Read(null);}
        internal void Read(Action<string> observe) {
            Available=false;
            try {
                if(!File.Exists(path)) {offset=0;return;}
                var info=new FileInfo(path);
                if(created!=info.CreationTimeUtc || info.Length<offset)offset=0;
                created=info.CreationTimeUtc;
                if(observe==null)offset=info.Length;
                if(info.Length==offset) {Available=true;return;}
                using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                    long limit=input.Length;
                    long start=Math.Max(offset,limit-65536);
                    if(start>limit)start=0;
                    input.Position=start;
                    byte[] buf=new byte[(int)(limit-start)];
                    int count=input.Read(buf,0,buf.Length);
                    if(count==0)return;
                    int last=Array.LastIndexOf(buf,(byte)10,count-1,count);
                    Available=true;
                    if(last<0){if(count==65536)offset=limit;return;}
                    offset=start+last+1;
                    foreach(string line in Encoding.UTF8.GetString(buf,0,last).Split('\n'))observe(line);
                }
            } catch(IOException){} catch(UnauthorizedAccessException){}
        }
    }

    sealed class AgRoute {
        internal const string Group="Antigravity", Daily="daily-cloudcode-pa.googleapis.com", License="aicode.googleapis.com";
        internal static bool IsHost(string target) {
            return String.Equals(target,Daily,StringComparison.OrdinalIgnoreCase) ||
                String.Equals(target,License,StringComparison.OrdinalIgnoreCase) ||
                String.Equals(target,"cloudcode-pa.googleapis.com",StringComparison.OrdinalIgnoreCase);
        }
        internal static int[] Order(int preferred) {
            return new[]{preferred}.Concat(new[]{1,2,0}.Where(i=>i!=preferred)).ToArray();
        }
        internal readonly DateTime[] Until=new DateTime[3];
        internal readonly string[] Feedback={"尚未验证","尚未验证","尚未验证"};
        internal readonly int[] Failures=new int[3];
        internal readonly int[] Tls={-1,-1,-1};
        internal int Active=-1;
        internal string Reason="等待首次选线";
        internal DateTime Since=DateTime.Now;
        internal DateTime NextCheck;
        internal Task<int[]> Checking;
        internal AgLog Log;
        internal bool Pending;
        internal int LicenseErrors;
        internal DateTime LastLicense;
        internal void Reject(int index,DateTime now,string reason,int minutes) {
            Until[index]=now.AddMinutes(minutes);
            Feedback[index]=reason;
            Pending=true;
            Reason=reason;
        }
        internal int Choose(int preferred,DateTime now) {
            if(Active>=0 && Until[Active]<=now && !Pending)return Active;
            foreach(int i in Order(preferred))
                if(Until[i]<=now && Tls[i]==2 && (!Pending || i!=Active))return i;
            foreach(int i in Order(preferred))
                if(Until[i]<=now && Tls[i]!=0 && (!Pending || i!=Active))return i;
            return -1;
        }
        internal void Sample(int[] result,DateTime now) {
            for(int i=0;i<3;i++) {
                Tls[i]=result[i];
                Failures[i]=result[i]==0 ? Failures[i]+1 : 0;
                if(Failures[i]>=2 && Until[i]<=now) {
                    if(i==Active)Reject(i,now,"连续两次模型接口 TLS 失败",3);
                    else {Until[i]=now.AddMinutes(3);Feedback[i]="模型接口 TLS 失败";}
                }
            }
            NextCheck=now.AddSeconds(Active>=0 && Failures[Active]==1 ? 12 : 180);
        }
        internal void Observe(AgLog.Event value,DateTime now) {
            if(Active<0 || Pending)return;
            if(value==AgLog.Event.Region)Reject(Active,now,"模型接口拒绝当前地区",30);
            if(value==AgLog.Event.Generation) {
                Feedback[Active]="已发起生成"; LicenseErrors=0;
            }
            if(value==AgLog.Event.License) {
                if(now-LastLicense>TimeSpan.FromMinutes(3))LicenseErrors=0;
                if(now-LastLicense<TimeSpan.FromSeconds(30))return;
                LastLicense=now;
                Feedback[Active]="配置接口地区受限";
                if(++LicenseErrors>=2)Reject(Active,now,"配置接口连续地区拒绝",30);
            }
        }
        internal void Select(int index,DateTime now,string reason) {
            Active=index;Pending=false;Since=now;Reason=reason;LicenseErrors=0;LastLicense=DateTime.MinValue;
        }
    }
}

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ProxyHub {
    public class Snapshot {
        public string Before, Applied;
        public int Enabled;
    }
    // Only manage the two user-level values we own. Never replace a newer client choice.
    sealed class SystemProxy {
        const string Subkey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        [DllImport("wininet.dll", SetLastError=true)]
        static extern bool InternetSetOption(IntPtr h,int option,IntPtr value,int length);
        readonly string file;
        readonly string key;
        readonly bool live;
        public SystemProxy(string dir,string testKey=null) {
            key=testKey??Subkey;
            live=testKey==null;
            file=Path.Combine(dir,"restore.json");
        }
        void Notify() {
            if (!live) return;
            InternetSetOption(IntPtr.Zero,39,IntPtr.Zero,0);
            InternetSetOption(IntPtr.Zero,37,IntPtr.Zero,0);
        }
        static int Enabled(RegistryKey k) {return Convert.ToInt32(k.GetValue("ProxyEnable",0));}
        static string Server(RegistryKey k) {return k.GetValue("ProxyServer") as string;}
        static bool Safe(string s) {
            return s==null || s=="" || Regex.IsMatch(s,@"(?i)^(?:http://)?(?:127\.0\.0\.1|localhost|\[::1\]):\d{1,5}$");
        }
        public string Describe(int port) {
            using(var k=Registry.CurrentUser.OpenSubKey(key)) {
                if(!String.IsNullOrEmpty(k.GetValue("AutoConfigURL") as string)) return "系统使用 PAC";
                if(Enabled(k)!=1) return "系统代理未启用";
                string server=Server(k);
                int value;
                if(!String.IsNullOrEmpty(server) && Safe(server) &&
                    int.TryParse(server.Substring(server.LastIndexOf(':')+1),out value))
                    return value==port ? "系统代理指向本入口" : "系统代理仍指向 "+value+"，未走本入口";
                return "系统使用其他代理";
            }
        }
        public bool Owns() {
            if (!File.Exists(file)) return false;
            using(var k=Registry.CurrentUser.OpenSubKey(key)) {
                var prev=Settings.Decode<Snapshot>(File.ReadAllText(file));
                return Enabled(k)==1 && Server(k)==prev.Applied;
            }
        }
        public void Apply(int port) {
            if (Owns()) return;
            using(var k=Registry.CurrentUser.OpenSubKey(key,true)) {
                string before=Server(k);
                if(!Safe(before) || !String.IsNullOrEmpty(k.GetValue("AutoConfigURL") as string))
                    throw new Exception("检测到非本机代理或 PAC。请保留现有设置，单独为应用指定入口。");
                var prev=new Snapshot { Before=before,Enabled=Enabled(k),Applied="127.0.0.1:"+port };
                Settings.Save(file,prev);
                try {
                    k.SetValue("ProxyServer",prev.Applied);
                    k.SetValue("ProxyEnable",1,RegistryValueKind.DWord);
                } catch { PutBack(k,prev); throw; }
                Notify();
            }
        }
        static void PutBack(RegistryKey k,Snapshot prev) {
            if(prev.Before==null) k.DeleteValue("ProxyServer",false);
            else k.SetValue("ProxyServer",prev.Before);
            k.SetValue("ProxyEnable",prev.Enabled,RegistryValueKind.DWord);
        }
        public void Restore() {
            if(!File.Exists(file)) return;
            var prev=Settings.Decode<Snapshot>(File.ReadAllText(file));
            if (!Safe(prev.Before) || !Safe(prev.Applied) || String.IsNullOrEmpty(prev.Applied))
                throw new Exception("无法安全还原系统代理，请检查 Windows 代理设置。");
            using(var k=Registry.CurrentUser.OpenSubKey(key,true)) {
                if (Enabled(k)==1 && Server(k)==prev.Applied) {
                    PutBack(k,prev);
                    Notify();
                }
            }
            File.Delete(file);
        }
    }
}

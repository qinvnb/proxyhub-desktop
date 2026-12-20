using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ProxyHub {
    // One core per helper lifetime. No driver call is made by the desktop process.
    sealed class RelayCore : IRelaySession {
        const string Core="ProxyHubCore.dll";
        static readonly string[] Files={Core,"WinDivert.dll","WinDivert64.sys"};
        static readonly Assembly Host=typeof(RelayCore).Assembly;
        static readonly string Folder=Path.Combine(Path.GetDirectoryName(Host.Location),"relay");
        readonly List<FileStream> leases=new List<FileStream>();
        bool started;
        public static bool Available {
            get { return Host.GetManifestResourceInfo("relay.sha256")!=null &&
                Files.All(name=>File.Exists(Path.Combine(Folder,name))); }
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr LoadLibraryEx(string file,IntPtr reserved,uint flags);
        [DllImport(Core,CallingConvention=CallingConvention.Cdecl)]
        static extern uint ProxyBridge_AddProxyConfig(int type,string address,ushort port,string user,string password,bool sendDomain);
        [DllImport(Core,CallingConvention=CallingConvention.Cdecl)]
        static extern uint ProxyBridge_AddRule(string name,string hosts,string ports,string domains,int protocol,int action,uint proxyId,bool localhost);
        [DllImport(Core,CallingConvention=CallingConvention.Cdecl)]
        static extern void ProxyBridge_SetTrafficLoggingEnabled(bool enabled);
        [DllImport(Core,CallingConvention=CallingConvention.Cdecl)]
        static extern bool ProxyBridge_Start();
        [DllImport(Core,CallingConvention=CallingConvention.Cdecl)]
        static extern bool ProxyBridge_Stop();
        // PB_FLOW in the pinned x64 ProxyBridge.h. Only read counters. Do not
        // pass IP addresses, process names or DNS results to the UI.
        [StructLayout(LayoutKind.Explicit,Size=168)]
        struct Flow {
            [FieldOffset(32)] public ulong Received;
            [FieldOffset(42)] public byte Udp;
        }
        [DllImport(Core,CallingConvention=CallingConvention.Cdecl)]
        static extern uint ProxyBridge_GetFlows([Out] Flow[] flows,uint max);
        readonly Flow[] flows=new Flow[64];
        public byte Activity() {
            uint count=ProxyBridge_GetFlows(flows,(uint)flows.Length);
            byte seen=0;
            for(int i=0;i<count;i++) {
                seen|=(byte)(flows[i].Udp==0?1:2);
                if(flows[i].Received>0)seen|=4;
            }
            return seen;
        }

        // Pin the opened files while in use. The expected hashes live in the managed
        // executable, never in a mutable sidecar next to an elevated DLL.
        internal void Verify() {
            if(!Available)throw new InvalidOperationException("缺少进程代理组件，请使用 build.ps1 -ProcessProxy 构建完整版本。");
            using(var manifest=new StreamReader(Host.GetManifestResourceStream("relay.sha256")))
            using(var sha=SHA256.Create()) {
                foreach(string name in Files) {
                    string path=Path.Combine(Folder,name);
                    var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    leases.Add(file);
                    if(BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")!=manifest.ReadLine())
                        throw new InvalidDataException("进程代理组件校验失败，请重新构建。");
                }
            }
        }

        // Configuring an inert rule is also used by the integration test. Only
        // Start() opens WinDivert. Keep the module loaded until the helper exits.
        internal void Configure(string name,int port,bool sky=false) {
            ProcessRelay.Validate(name,port,0);
            Verify();
            const uint dllFolder=0x100, system32=0x800;
            if(LoadLibraryEx(Path.Combine(Folder,Core),IntPtr.Zero,dllFolder|system32)==IntPtr.Zero)
                throw new InvalidOperationException("无法加载代理组件，Windows 错误 "+Marshal.GetLastWin32Error()+"。");
            const int socks5=1, both=2, proxy=0;
            ProxyBridge_SetTrafficLoggingEnabled(false);
            uint id=ProxyBridge_AddProxyConfig(socks5,sky?Settings.SkyAddress:"127.0.0.1",(ushort)port,null,null,true);
            if(id==0 || ProxyBridge_AddRule(name,"*","*","*",both,proxy,id,false)==0)
                throw new InvalidOperationException("核心拒绝了进程代理规则。");
        }

        internal void Start(string name,int port,bool sky=false) {
            Configure(name,port,sky);
            var ip=IPGlobalProperties.GetIPGlobalProperties();
            if(ip.GetActiveTcpListeners().Any(p=>p.Port==34010) || ip.GetActiveUdpListeners().Any(p=>p.Port==34011))
                throw new InvalidOperationException("中继端口 TCP 34010 或 UDP 34011 已占用，请先停止其他代理中继。");
            if(!ProxyBridge_Start())throw new InvalidOperationException("WinDivert 启动失败，请检查驱动签名、权限和系统提示。");
            started=true;
            if(!ip.GetActiveTcpListeners().Any(p=>p.Port==34010) || !ip.GetActiveUdpListeners().Any(p=>p.Port==34011))
                throw new InvalidOperationException("TCP 或 UDP 中继未就绪，已取消启用。");
        }
        public void Dispose() {
            try { if(started)ProxyBridge_Stop(); }
            finally {
                started=false;
                foreach(var file in leases)file.Dispose();
                leases.Clear();
            }
        }
    }
}

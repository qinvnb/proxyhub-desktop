using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;
using Microsoft.Win32.SafeHandles;

namespace ProxyHub {
    // Restrict the ephemeral loopback adapter to the child core, without storing credentials.
    static class Peer {
        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedTcpTable([Out] byte[] table,ref int size,bool sort,int family,int kind,int reserved);
        [DllImport("kernel32.dll")]
        static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(SafeProcessHandle process,int flags,StringBuilder path,ref int size);
        [ThreadStatic] static byte[] rows;
        const int Loopback=0x0100007f;
        static int Port(int offset) {return rows[offset]*256+rows[offset+1];}
        // Reuse capacity, never table contents. Each decision uses a fresh Windows snapshot.
        const int Listeners=3, Connections=4, IPv4=2, IPv6=23;
        static int Snapshot(int kind,int family=IPv4) {
            if(rows==null)rows=new byte[16384];
            int bytes=rows.Length;
            uint error=GetExtendedTcpTable(rows,ref bytes,false,family,kind,0);
            if(error==122) {
                rows=new byte[bytes+4096];
                bytes=rows.Length;
                if(GetExtendedTcpTable(rows,ref bytes,false,family,kind,0)!=0)return -1;
            } else if(error!=0)return -1;
            int count=BitConverter.ToInt32(rows,0);
            return count>=0 && count<=(rows.Length-4)/(family==IPv4?24:56) ? count : -1;
        }
        // Identify the owner of a loopback-reachable IPv4 listener, never by port alone.
        public static string ListenerName(int port) {
            return Path.GetFileName(ImagePath(ListenerPid(port,Loopback)));
        }
        internal static bool OwnsEntry(int pid,int port) {
            return pid>0 && ListenerPid(port,Loopback)==pid &&
                ListenerPid(port,BitConverter.ToInt32(IPAddress.Parse(Settings.SkyAddress).GetAddressBytes(),0))==pid;
        }
        static int ListenerPid(int port,int address) {
            int count=Snapshot(Listeners), pid=0;
            for(int j=0;j<count;j++) {
                int start=4+24*j;
                if(Port(start+8)!=port)continue;
                int ip=BitConverter.ToInt32(rows,start+4);
                if(ip!=0 && ip!=address)continue;
                int owner=BitConverter.ToInt32(rows,start+20);
                if(owner<=0 || (pid!=0 && pid!=owner))return 0;
                pid=owner;
            }
            return pid;
        }
        internal static string ImagePath(int pid) {
            if(pid<=0)return null;
            // The .NET Framework process list can omit elevated proxy clients.
            const uint QueryLimitedInformation=0x1000;
            using(var handle=OpenProcess(QueryLimitedInformation,false,pid)) {
                if(handle.IsInvalid)return null;
                var path=new StringBuilder(32768);
                int size=path.Capacity;
                return QueryFullProcessImageName(handle,0,path,ref size)?path.ToString():null;
            }
        }
        [DllImport("kernel32.dll")]
        static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out int pid);
        internal static void RequireServer(SafePipeHandle pipe,int expected) {
            int actual;
            if(expected<=0 || !GetNamedPipeServerProcessId(pipe,out actual) || actual!=expected)
                throw new IOException("控制管道的服务进程不匹配。");
        }
        // IPv4 listeners can be matched directly. An IPv6 wildcard may be
        // dual-stack, so confirm only those ambiguous cases over IPv4.
        public static bool[] Listening(int[] ports) {
            var found=new bool[ports.Length];
            int n=Snapshot(Listeners);
            for(int j=0;j<n;j++) {
                int row=4+24*j, ip=BitConverter.ToInt32(rows,row+4);
                if(ip!=0 && ip!=Loopback)continue;
                int i=Array.IndexOf(ports,Port(row+8));
                if(i>=0)found[i]=true;
            }
            if(Array.IndexOf(found,false)<0)return found;
            int v6=n<0?-1:Snapshot(Listeners,IPv6);
            for(int i=0;i<ports.Length;i++) {
                if(found[i])continue;
                if(v6>=0) {
                    int j=0;
                    while(j<v6 && Port(4+56*j+20)!=ports[i])j++;
                    if(j==v6)continue;
                }
                using(var c=new TcpClient()) {
                    try {found[i]=c.ConnectAsync(IPAddress.Loopback,ports[i]).Wait(250);}
                    catch(AggregateException){}
                    catch(SocketException){}
                }
            }
            return found;
        }
        // Domain matches may precede process resolution in Mihomo.
        internal static Dictionary<int,int> EntryOwners(int entry) {
            var result=new Dictionary<int,int>();
            int count=Snapshot(Connections);
            for(int i=0;i<count;i++) {
                int row=4+i*24;
                if(BitConverter.ToInt32(rows,row)!=5 || Port(row+16)!=entry ||
                    BitConverter.ToInt32(rows,row+4)!=Loopback || BitConverter.ToInt32(rows,row+12)!=Loopback)continue;
                result[Port(row+8)]=BitConverter.ToInt32(rows,row+20);
            }
            return result;
        }
        public static bool IsCore(TcpClient socket,int pid) {
            if(pid<=0)return false;
            var from=(IPEndPoint)socket.Client.RemoteEndPoint;
            var to=(IPEndPoint)socket.Client.LocalEndPoint;
            if(!IPAddress.IsLoopback(from.Address))return false;
            int count=Snapshot(Connections);
            for(int j=0;j<count;j++) {
                int start=4+24*j;
                if(BitConverter.ToInt32(rows,start+20)==pid && Port(start+8)==from.Port && Port(start+16)==to.Port &&
                    BitConverter.ToInt32(rows,start+4)==Loopback && BitConverter.ToInt32(rows,start+12)==Loopback)
                    return true;
            }
            return false;
        }
    }
}

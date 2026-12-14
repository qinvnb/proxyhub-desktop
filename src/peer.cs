using System;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace ProxyHub {
    // Restrict the ephemeral loopback adapter to the child core, without storing credentials.
    static class Peer {
        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool sort,int family,int kind,int reserved);
        static int Port(int raw) {return ((raw&255)<<8)|((raw>>8)&255);}
        public static bool IsCore(TcpClient socket,int pid) {
            if(pid<=0)return false;
            var from=(IPEndPoint)socket.Client.RemoteEndPoint;
            var to=(IPEndPoint)socket.Client.LocalEndPoint;
            if(!IPAddress.IsLoopback(from.Address))return false;
            int size=0;
            const int ipv4=2,ownerPidConnections=4;
            GetExtendedTcpTable(IntPtr.Zero,ref size,false,ipv4,ownerPidConnections,0);
            if(size<4)return false;
            size+=4096;
            IntPtr ptr=Marshal.AllocHGlobal(size);
            try {
                if(GetExtendedTcpTable(ptr,ref size,false,ipv4,ownerPidConnections,0)!=0)return false;
                int count=Marshal.ReadInt32(ptr);
                for(int j=0;j<count;j++) {
                    int start=4+24*j;
                    if(Marshal.ReadInt32(ptr,start+20)==pid &&
                       Port(Marshal.ReadInt32(ptr,start+8))==from.Port &&
                       Port(Marshal.ReadInt32(ptr,start+16))==to.Port &&
                       Marshal.ReadInt32(ptr,start+4)==0x0100007f && Marshal.ReadInt32(ptr,start+12)==0x0100007f)
                        return true;
                }
                return false;
            } finally {Marshal.FreeHGlobal(ptr);}
        }
    }
}

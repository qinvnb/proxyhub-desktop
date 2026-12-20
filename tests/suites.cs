namespace ProxyHub {
    static class TestSuites {
        internal static void Run() {
            FirstRunTests.Run();
            SocksProbeTests.Run();
            RelayTests.Run();
        }
    }
}

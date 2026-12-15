namespace RDP4me
{
    static class RelayMain
    {
        static int Main(string[] args)
        {
            int port = 21950;
            if (args.Length > 0 && !int.TryParse(args[0], out port)) port = 21950;
            return RelayServer.Run(port);
        }
    }
}

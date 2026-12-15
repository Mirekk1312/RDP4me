namespace RDP4me
{
    static class RelayMain
    {
        // rdp4me-relay [port] [súbor technikov]
        static int Main(string[] args)
        {
            int port = 21950;
            if (args.Length > 0 && !int.TryParse(args[0], out port)) port = 21950;
            string technicians = args.Length > 1 ? args[1] : "technici.txt";
            return RelayServer.Run(port, technicians);
        }
    }
}

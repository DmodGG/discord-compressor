namespace DiscordCompressor;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Headless mode for testing: DiscordCompressor.exe --cli <file>
        if (args.Length == 2 && args[0] == "--cli")
        {
            try
            {
                var progress = new Progress<(double pct, string status)>(_ => { });
                var outPath = Compressor.Compress(args[1], progress, CancellationToken.None);
                var plan = Compressor.Plan(Compressor.Probe(args[1]));
                File.WriteAllText(args[1] + ".result.txt",
                    $"OK|{outPath}|{new FileInfo(outPath).Length}|gpu={Compressor.NvencAvailable()}|{plan.Label}");
            }
            catch (Exception ex)
            {
                File.WriteAllText(args[1] + ".result.txt", "ERR|" + ex.Message);
            }
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(args.Where(File.Exists).ToArray()));
    }
}

namespace ClaudePet;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--make-icon")
        {
            PixelIcon.WriteIco(args[1]);
            return;
        }
        using var mutex = new Mutex(true, @"Local\ClaudePet.SingleInstance", out bool first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        Application.Run(new PetForm());
    }
}

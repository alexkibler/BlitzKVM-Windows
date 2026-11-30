namespace BlitzKvm.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("--decode-only"))
        {
            Environment.ExitCode = VideoProbe.RunAsync(args).GetAwaiter().GetResult();
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new SessionContext(args));
    }
}

internal sealed class SessionContext : ApplicationContext
{
    private readonly List<MainForm> windows = [];
    public SessionContext(string[] args)
    {
        Open(args);
        int second = Array.IndexOf(args, "--second-address");
        if (second >= 0 && second + 1 < args.Length)
        {
            var extra = args.ToList(); int address = extra.IndexOf("--address");
            if (address >= 0 && address + 1 < extra.Count) extra[address + 1] = args[second + 1];
            else extra.AddRange(["--address", args[second + 1]]);
            int report = extra.IndexOf("--report"); if (report >= 0 && report + 1 < extra.Count) extra[report + 1] += ".second.json";
            Open(extra.ToArray());
        }
    }
    private void Open(string[] args)
    {
        var window = new MainForm(args); windows.Add(window);
        window.NewWindowRequested += () => Open([]);
        window.FormClosed += (_, _) => { windows.Remove(window); if (windows.Count == 0) ExitThread(); };
        window.Show();
    }
}

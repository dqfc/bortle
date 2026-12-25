using Bortle.Core;

namespace Bortle;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;

        var smoke = Option("--smoke-test");
        var data = Option("--data") ?? (smoke != null ? Path.Combine(smoke, "data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Bortle"));
        data = Path.GetFullPath(data);
        Directory.CreateDirectory(data);
        Log.File = Path.Combine(data, "bortle.log");

        ApplicationConfiguration.Initialize();
        if (smoke != null) return SmokeTest.Run(data, Path.GetFullPath(smoke), Option("--samples"));

        // Two copies sharing one library file would overwrite each other's changes.
        var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..16];
        using var single = new Mutex(true, "Bortle-" + id, out var first);
        if (!first)
        {
            MessageBox.Show("Bortle is already running.", "Bortle", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        Application.ThreadException += (_, e) =>
        {
            Log.Write("Unexpected error", e.Exception);
            MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message, "Bortle", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal error", e.ExceptionObject as Exception);
        using var app = new AppState(data);
        Application.Run(new MainForm(app));
        return 0;
    }
}

static class Log
{
    static readonly Lock Gate = new();
    public static string? File { get; set; }

    public static void Write(string what, Exception? e)
    {
        if (File == null) return;
        lock (Gate)
            try
            {
                if (System.IO.File.Exists(File) && new FileInfo(File).Length > 1 << 20) System.IO.File.Delete(File);
                System.IO.File.AppendAllText(File, $"{DateTime.Now:s} {what}: {e}{Environment.NewLine}");
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }
}

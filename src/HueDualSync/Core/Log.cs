namespace HueDualSync.Core;

/// <summary>Tiny logger: file in %APPDATA%\HueDualSync\log.txt, plus console and listeners.</summary>
public static class Log
{
    private static readonly object Gate = new();
    public static event Action<string>? Line;
    public static bool ToConsole { get; set; }

    public static void Write(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {message}";
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                var path = Path.Combine(AppSettings.Folder, "log.txt");
                if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
                    File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch { /* logging must never break syncing */ }
            if (ToConsole) Console.WriteLine(line);
        }
        Line?.Invoke(line);
    }
}

namespace TrainerBridge.Core;

/// <summary>
/// Where the Zwift app's launcher is (<see cref="ClickUnlockMethod.Zwift"/>): the path chosen in the settings
/// (<see cref="BridgeConfig.ZwiftLauncher"/>), else where Windows lists the installed Zwift app (its installer notes its
/// folder and the launcher as its icon), else the usual folders. The bridge starts Zwift only through the launcher: it
/// hands the game the sign-in; the game itself (ZwiftApp.exe) is never started directly. Zwift is not in the Microsoft
/// Store: <see cref="DownloadUrl"/> is the only place to get it for Windows.
/// </summary>
public static class ZwiftInstall
{
    public const string LauncherName = "ZwiftLauncher.exe";
    public const string DownloadUrl = "https://www.zwift.com/download";

    /// <summary>One installed program as Windows lists it (the uninstall entries: name, publisher, folder, icon).</summary>
    public readonly record struct Listed(string? Name, string? Publisher, string? Location, string? Icon);

    /// <summary>The launcher of a listed program that is the Zwift app (its icon, else in its folder), or null.</summary>
    public static string? FromListing(Listed p)
    {
        if (p.Name is not { } name || !name.TrimStart().StartsWith("Zwift", StringComparison.OrdinalIgnoreCase)) return null;
        if (p.Publisher is { Length: > 0 } pub && !pub.Contains("Zwift", StringComparison.OrdinalIgnoreCase)) return null;
        if (Clean(p.Icon) is { } icon && Path.GetFileName(icon).Equals(LauncherName, StringComparison.OrdinalIgnoreCase)) return icon;
        return Clean(p.Location) is { } dir ? Path.Combine(dir, LauncherName) : null;
    }

    /// <summary>The places to look, best first: the chosen one, the listed Zwift apps, then the launcher in each usual folder.</summary>
    public static IEnumerable<string> Candidates(string? configured, IEnumerable<Listed> listed, IEnumerable<string> usualFolders)
    {
        if (Clean(configured) is { } c)
            yield return c.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? c : Path.Combine(c, LauncherName);
        foreach (var p in listed)
            if (FromListing(p) is { } l) yield return l;
        foreach (var dir in usualFolders) yield return Path.Combine(dir, LauncherName);
    }

    /// <summary>The first candidate that is there, or null (not installed, or somewhere only the user knows).</summary>
    public static string? Find(string? configured, IEnumerable<Listed> listed, IEnumerable<string> usualFolders, Func<string, bool> exists) =>
        Candidates(configured, listed, usualFolders).FirstOrDefault(exists);

    /// <summary>
    /// The usual folders: Zwift's own default (Program Files (x86)\Zwift), the other Program Files, the user's programs,
    /// and on each drive Zwift, Games\Zwift and the Program Files folders.
    /// </summary>
    public static IEnumerable<string> UsualFolders(string programFilesX86, string programFiles, string localAppData, IEnumerable<string> driveRoots)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> All()
        {
            if (programFilesX86.Length > 0) yield return Path.Combine(programFilesX86, "Zwift");
            if (programFiles.Length > 0) yield return Path.Combine(programFiles, "Zwift");
            if (localAppData.Length > 0) yield return Path.Combine(localAppData, "Programs", "Zwift");
            foreach (var root in driveRoots)
            {
                yield return Path.Combine(root, "Zwift");
                yield return Path.Combine(root, "Games", "Zwift");
                yield return Path.Combine(root, "Program Files (x86)", "Zwift");
                yield return Path.Combine(root, "Program Files", "Zwift");
            }
        }
        foreach (var f in All())
            if (seen.Add(f)) yield return f;
    }

    /// <summary>
    /// The launcher for a file the user picked: the launcher itself, or the one next to it (ZwiftApp.exe was picked); null
    /// when there is none (the bridge does not start the game directly).
    /// </summary>
    public static string? LauncherFor(string picked, Func<string, bool> exists)
    {
        if (Clean(picked) is not { } p) return null;
        if (Path.GetFileName(p).Equals(LauncherName, StringComparison.OrdinalIgnoreCase)) return exists(p) ? p : null;
        var next = Path.Combine(Path.GetDirectoryName(p) ?? "", LauncherName);
        return exists(next) ? next : null;
    }

    /// <summary>A path as the registry or the user gives it: quotes, an icon index (",0") and spaces off; null when empty.</summary>
    static string? Clean(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = path.Trim();
        int comma = p.LastIndexOf(',');
        if (comma > 0 && int.TryParse(p[(comma + 1)..].Trim(), out _)) p = p[..comma].Trim();
        p = p.Trim('"').Trim();
        return p.Length == 0 ? null : p.TrimEnd('\\', '/') is { Length: > 0 } t && !t.EndsWith(':') ? t : p;
    }
}

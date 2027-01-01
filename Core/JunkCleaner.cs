using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ClutterSweep.Core;

public enum CleanCategoryGroup
{
    WindowsJunk,
    BrowserCache,
    SystemQuickFix
}

public sealed class CleanTarget : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private long _scannedBytes;
    private int _scannedFiles;
    private string _statusText = "Ready";

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required CleanCategoryGroup Group { get; init; }
    public bool RequiresAdmin { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(); }
    }

    public long ScannedBytes
    {
        get => _scannedBytes;
        set { _scannedBytes = value; OnPropertyChanged(); OnPropertyChanged(nameof(FormattedSize)); }
    }

    public int ScannedFiles
    {
        get => _scannedFiles;
        set { _scannedFiles = value; OnPropertyChanged(); }
    }

    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    public string FormattedSize => ScannedBytes > 0 ? FormatHelper.FormatBytes(ScannedBytes) : "0 B";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}

public sealed class CleanResult
{
    public string TargetId { get; init; } = "";
    public string TargetName { get; init; } = "";
    public long BytesFreed { get; init; }
    public int FilesDeleted { get; init; }
    public int FilesSkipped { get; init; }
    public string Note { get; init; } = "";
}

public static class JunkCleaner
{
    public static List<CleanTarget> CreateDefaultTargets()
    {
        return new List<CleanTarget>
        {
            // Windows Junk
            new()
            {
                Id = "user_temp",
                Name = "User Temp Files",
                Description = "Temporary files created by apps in %TEMP%",
                Group = CleanCategoryGroup.WindowsJunk,
                IsSelected = true
            },
            new()
            {
                Id = "win_temp",
                Name = "Windows System Temp",
                Description = "System-wide temporary files in C:\\Windows\\Temp",
                Group = CleanCategoryGroup.WindowsJunk,
                RequiresAdmin = true,
                IsSelected = true
            },
            new()
            {
                Id = "recycle_bin",
                Name = "Recycle Bin",
                Description = "Permanently empty deleted items across drives",
                Group = CleanCategoryGroup.WindowsJunk,
                IsSelected = true
            },
            new()
            {
                Id = "shader_cache",
                Name = "DirectX & GPU Shader Caches",
                Description = "D3DSCache, NVIDIA DX/GLCache, AMD DxCache",
                Group = CleanCategoryGroup.WindowsJunk,
                IsSelected = true
            },
            new()
            {
                Id = "crash_dumps",
                Name = "Crash Dumps & Error Reports",
                Description = "WER report archives, CrashDumps, Windows Minidump",
                Group = CleanCategoryGroup.WindowsJunk,
                IsSelected = true
            },
            new()
            {
                Id = "win_update_cache",
                Name = "Windows Update & Delivery Cache",
                Description = "Old downloaded update packages & Delivery Optimization files",
                Group = CleanCategoryGroup.WindowsJunk,
                RequiresAdmin = true,
                IsSelected = true
            },
            new()
            {
                Id = "prefetch",
                Name = "Windows Prefetch Cache",
                Description = "Stale app launch prefetch traces (rebuilt automatically)",
                Group = CleanCategoryGroup.WindowsJunk,
                RequiresAdmin = true,
                IsSelected = false
            },

            // Browser Caches (Logins, cookies, bookmarks & history are NEVER touched)
            new()
            {
                Id = "chrome_cache",
                Name = "Google Chrome Cache",
                Description = "HTTP, Code & GPU cache only (keeps logins & bookmarks)",
                Group = CleanCategoryGroup.BrowserCache,
                IsSelected = true
            },
            new()
            {
                Id = "edge_cache",
                Name = "Microsoft Edge Cache",
                Description = "HTTP, Code & GPU cache only (keeps logins & bookmarks)",
                Group = CleanCategoryGroup.BrowserCache,
                IsSelected = true
            },
            new()
            {
                Id = "brave_cache",
                Name = "Brave Browser Cache",
                Description = "HTTP, Code & GPU cache only (keeps logins & bookmarks)",
                Group = CleanCategoryGroup.BrowserCache,
                IsSelected = true
            },
            new()
            {
                Id = "firefox_cache",
                Name = "Mozilla Firefox Cache",
                Description = "Profile cache2 folder only (keeps logins & bookmarks)",
                Group = CleanCategoryGroup.BrowserCache,
                IsSelected = true
            },

            // Network & System Quick-Fixes
            new()
            {
                Id = "dns_flush",
                Name = "Flush DNS Resolver Cache",
                Description = "Clears stale DNS entries to fix slow or broken lookups",
                Group = CleanCategoryGroup.SystemQuickFix,
                IsSelected = true
            },
            new()
            {
                Id = "thumb_cache",
                Name = "Thumbnail & Icon Cache",
                Description = "Removes unlocked Explorer thumbcache & iconcache files",
                Group = CleanCategoryGroup.SystemQuickFix,
                IsSelected = true
            }
        };
    }

    public static (long bytes, int files) ScanTarget(CleanTarget target)
    {
        if (target.Id == "dns_flush")
            return (0, 0);

        if (target.Id == "recycle_bin")
        {
            var info = new SHQUERYRBINFO { cbSize = (uint)Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) == 0)
            {
                return (info.i64Size, (int)Math.Min(info.i64NumItems, int.MaxValue));
            }
            return (0, 0);
        }

        if (target.Id == "thumb_cache")
        {
            return MeasurePatternFiles(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer"),
                new[] { "thumbcache_*.db", "iconcache_*.db" });
        }

        long totalBytes = 0;
        int totalFiles = 0;
        foreach (var dir in ResolveDirectories(target.Id))
        {
            var (b, f) = MeasureDirectory(dir);
            totalBytes += b;
            totalFiles += f;
        }
        return (totalBytes, totalFiles);
    }

    public static CleanResult CleanTargetItem(CleanTarget target)
    {
        if (target.Id == "dns_flush")
        {
            bool ok = FlushDnsCache();
            return new CleanResult
            {
                TargetId = target.Id,
                TargetName = target.Name,
                Note = ok ? "DNS resolver cache flushed." : "DNS flush attempted."
            };
        }

        if (target.Id == "recycle_bin")
        {
            var (beforeBytes, beforeFiles) = ScanTarget(target);
            if (beforeFiles == 0 && beforeBytes == 0)
            {
                return new CleanResult
                {
                    TargetId = target.Id,
                    TargetName = target.Name,
                    Note = "Recycle Bin is already empty."
                };
            }

            uint flags = SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND;
            int hr = SHEmptyRecycleBin(IntPtr.Zero, null, flags);
            return new CleanResult
            {
                TargetId = target.Id,
                TargetName = target.Name,
                BytesFreed = hr == 0 ? beforeBytes : 0,
                FilesDeleted = hr == 0 ? beforeFiles : 0,
                Note = hr == 0 ? "Recycle Bin emptied." : $"Skipped (HR 0x{hr:X8})"
            };
        }

        if (target.Id == "thumb_cache")
        {
            string explorerDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Microsoft\Windows\Explorer");
            var (freed, deleted, skipped) = DeletePatternFiles(explorerDir, new[] { "thumbcache_*.db", "iconcache_*.db" });
            return new CleanResult
            {
                TargetId = target.Id,
                TargetName = target.Name,
                BytesFreed = freed,
                FilesDeleted = deleted,
                FilesSkipped = skipped,
                Note = deleted > 0
                    ? $"Removed {deleted} cache files ({skipped} locked by Explorer)."
                    : "All thumbnail caches in use or already clean."
            };
        }

        long totalFreed = 0;
        int totalDeleted = 0;
        int totalSkipped = 0;

        foreach (var dir in ResolveDirectories(target.Id))
        {
            var (freed, deleted, skipped) = CleanDirectoryContents(dir);
            totalFreed += freed;
            totalDeleted += deleted;
            totalSkipped += skipped;
        }

        return new CleanResult
        {
            TargetId = target.Id,
            TargetName = target.Name,
            BytesFreed = totalFreed,
            FilesDeleted = totalDeleted,
            FilesSkipped = totalSkipped,
            Note = totalDeleted > 0
                ? $"Freed {FormatHelper.FormatBytes(totalFreed)} ({totalDeleted} files)"
                : (totalSkipped > 0 ? $"{totalSkipped} files in use (skipped)" : "Already clean")
        };
    }

    public static bool FlushDnsCache()
    {
        try
        {
            if (DnsFlushResolverCache())
                return true;
        }
        catch
        {
            // Fallback to ipconfig
        }

        try
        {
            var psi = new ProcessStartInfo("ipconfig", "/flushdns")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(4000);
            return p?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static List<string> ResolveDirectories(string targetId)
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        var dirs = new List<string>();
        switch (targetId)
        {
            case "user_temp":
                dirs.Add(Path.GetTempPath());
                break;

            case "win_temp":
                dirs.Add(Path.Combine(winDir, "Temp"));
                break;

            case "shader_cache":
                dirs.Add(Path.Combine(localAppData, "D3DSCache"));
                dirs.Add(Path.Combine(localAppData, @"NVIDIA\DXCache"));
                dirs.Add(Path.Combine(localAppData, @"NVIDIA\GLCache"));
                dirs.Add(Path.Combine(localAppData, @"AMD\DxCache"));
                dirs.Add(Path.Combine(localAppData, @"Intel\ShaderCache"));
                break;

            case "crash_dumps":
                dirs.Add(Path.Combine(localAppData, "CrashDumps"));
                dirs.Add(Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive"));
                dirs.Add(Path.Combine(programData, @"Microsoft\Windows\WER\ReportQueue"));
                dirs.Add(Path.Combine(winDir, "Minidump"));
                break;

            case "win_update_cache":
                dirs.Add(Path.Combine(winDir, @"SoftwareDistribution\Download"));
                dirs.Add(Path.Combine(winDir, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"));
                break;

            case "prefetch":
                dirs.Add(Path.Combine(winDir, "Prefetch"));
                break;

            case "chrome_cache":
                AddChromiumCacheDirs(dirs, Path.Combine(localAppData, @"Google\Chrome\User Data"));
                break;

            case "edge_cache":
                AddChromiumCacheDirs(dirs, Path.Combine(localAppData, @"Microsoft\Edge\User Data"));
                break;

            case "brave_cache":
                AddChromiumCacheDirs(dirs, Path.Combine(localAppData, @"BraveSoftware\Brave-Browser\User Data"));
                break;

            case "firefox_cache":
                string ffProfiles = Path.Combine(localAppData, @"Mozilla\Firefox\Profiles");
                if (Directory.Exists(ffProfiles))
                {
                    try
                    {
                        foreach (var prof in Directory.GetDirectories(ffProfiles))
                        {
                            dirs.Add(Path.Combine(prof, "cache2"));
                            dirs.Add(Path.Combine(prof, "startupCache"));
                        }
                    }
                    catch { }
                }
                break;
        }

        return dirs.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AddChromiumCacheDirs(List<string> dirs, string userDataRoot)
    {
        if (!Directory.Exists(userDataRoot)) return;
        string[] cacheSubfolders =
        {
            @"Cache\Cache_Data",
            "Cache",
            "Code Cache",
            "GPUCache",
            "GrShaderCache",
            "ShaderCache"
        };

        try
        {
            var profileDirs = new List<string>();
            string defaultProf = Path.Combine(userDataRoot, "Default");
            if (Directory.Exists(defaultProf)) profileDirs.Add(defaultProf);

            foreach (var dir in Directory.GetDirectories(userDataRoot, "Profile *"))
                profileDirs.Add(dir);

            foreach (var prof in profileDirs)
            {
                foreach (var sub in cacheSubfolders)
                {
                    string candidate = Path.Combine(prof, sub);
                    if (Directory.Exists(candidate))
                        dirs.Add(candidate);
                }
            }

            string rootShader = Path.Combine(userDataRoot, "ShaderCache");
            if (Directory.Exists(rootShader)) dirs.Add(rootShader);
            string rootGrShader = Path.Combine(userDataRoot, "GrShaderCache");
            if (Directory.Exists(rootGrShader)) dirs.Add(rootGrShader);
        }
        catch { }
    }

    private static (long bytes, int files) MeasureDirectory(string path)
    {
        long bytes = 0;
        int files = 0;
        try
        {
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count > 0)
            {
                string current = stack.Pop();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(current))
                    {
                        try
                        {
                            bytes += new FileInfo(file).Length;
                            files++;
                        }
                        catch { }
                    }
                    foreach (var sub in Directory.EnumerateDirectories(current))
                    {
                        // Avoid following reparse points / symlinks
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0)
                            stack.Push(sub);
                    }
                }
                catch { }
            }
        }
        catch { }
        return (bytes, files);
    }

    private static (long bytes, int files) MeasurePatternFiles(string dir, string[] patterns)
    {
        long bytes = 0;
        int files = 0;
        if (!Directory.Exists(dir)) return (0, 0);
        foreach (var pattern in patterns)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, pattern))
                {
                    try
                    {
                        bytes += new FileInfo(file).Length;
                        files++;
                    }
                    catch { }
                }
            }
            catch { }
        }
        return (bytes, files);
    }

    private static (long freed, int deleted, int skipped) DeletePatternFiles(string dir, string[] patterns)
    {
        long freed = 0;
        int deleted = 0;
        int skipped = 0;
        if (!Directory.Exists(dir)) return (0, 0, 0);
        foreach (var pattern in patterns)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, pattern))
                {
                    try
                    {
                        long len = new FileInfo(file).Length;
                        File.Delete(file);
                        freed += len;
                        deleted++;
                    }
                    catch
                    {
                        skipped++;
                    }
                }
            }
            catch { }
        }
        return (freed, deleted, skipped);
    }

    private static (long freed, int deleted, int skipped) CleanDirectoryContents(string rootDir)
    {
        long freed = 0;
        int deleted = 0;
        int skipped = 0;

        if (!Directory.Exists(rootDir)) return (0, 0, 0);

        try
        {
            foreach (var file in Directory.EnumerateFiles(rootDir))
            {
                try
                {
                    var fi = new FileInfo(file);
                    long len = fi.Length;
                    if (fi.IsReadOnly) fi.IsReadOnly = false;
                    fi.Delete();
                    freed += len;
                    deleted++;
                }
                catch
                {
                    skipped++;
                }
            }

            foreach (var sub in Directory.EnumerateDirectories(rootDir))
            {
                try
                {
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                        continue;

                    var (subFreed, subDel, subSkip) = CleanDirectoryContents(sub);
                    freed += subFreed;
                    deleted += subDel;
                    skipped += subSkip;

                    if (Directory.GetFileSystemEntries(sub).Length == 0)
                    {
                        Directory.Delete(sub, false);
                    }
                }
                catch
                {
                    // Directory in use or access denied
                }
            }
        }
        catch
        {
            // Access denied on rootDir
        }

        return (freed, deleted, skipped);
    }

    #region Native Interop

    private const uint SHERB_NOCONFIRMATION = 0x00000001;
    private const uint SHERB_NOPROGRESSUI = 0x00000002;
    private const uint SHERB_NOSOUND = 0x00000004;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO
    {
        public uint cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DnsFlushResolverCache();

    #endregion
}

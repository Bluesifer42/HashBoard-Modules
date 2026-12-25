using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using HashBoard.Kit;

namespace HashBoard.Lights;

/// <summary>
/// OpenRGB (openrgb.org, GPL-2.0-or-later), kept in this module's own folder and run out of sight as a separate program:
/// nothing is installed in Windows, it answers on this PC only, and it closes with HashBoard. It is told to look for the
/// lights this module knows and nothing else, so it doesn't probe the rest of the PC.
/// </summary>
public sealed class OpenRgbProgram : ILightEngine
{
    // The newest official build that finds ASUS TUF keyboards: in 1.0 and 1.1 that check is the wrong way round
    // (AsusTUFLaptopDetect_Windows.cpp goes on only when asking Windows for the laptop's model has failed).
    public const string Version = "1.0rc3.1";
    public const string Address = "https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_candidate_1.0rc3.1/OpenRGB_1.0rc3.1_Windows_64_5e81e26.zip";
    public const long Size = 13_957_118;
    public const string Sha256 = "c8403bb964e7871de2748014c64c5a25138c5171e150e11b83d30b6d526fe858";

    /// <summary>What it looks for, by OpenRGB's names. Everything else it knows is switched off.</summary>
    public static readonly string[] Wanted = { "ASUS TUF Laptop" };

    readonly object _gate = new();
    readonly string _folder;
    Process? _process;
    int _port;

    public OpenRgbProgram(string folder) => _folder = folder;

    string Program => Path.Combine(_folder, Version, "OpenRGB Windows 64-bit", "OpenRGB.exe");
    public bool Here => File.Exists(Program);
    public string Problem { get; private set; } = "";

    // ------------------------------------------------------------------ getting it

    public async Task<string?> GetAsync()
    {
        if (Here) return null;
        var zip = Path.Combine(_folder, "get.zip");
        var fresh = Path.Combine(_folder, Version + ".new");
        try
        {
            Directory.CreateDirectory(_folder);
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            using (var from = await http.GetStreamAsync(Address))
            using (var to = File.Create(zip))
                await from.CopyToAsync(to);
            return await Task.Run(() =>
            {
                if (Wrong(zip, Size, Sha256) is string why) return why;
                if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
                ZipFile.ExtractToDirectory(zip, fresh);
                Directory.Move(fresh, Path.Combine(_folder, Version));
                return Here ? null : "The download didn't have OpenRGB in it.";
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or UnauthorizedAccessException or InvalidDataException)
        {
            return "OpenRGB couldn't be fetched: " + ex.Message;
        }
        finally { try { File.Delete(zip); } catch { } }
    }

    /// <summary>Null when a file is exactly the one expected, else what is wrong with it.</summary>
    public static string? Wrong(string file, long size, string sha256)
    {
        using var f = File.OpenRead(file);
        if (f.Length != size) return $"The download isn't whole ({f.Length:N0} of {size:N0} bytes). Try again.";
        return Convert.ToHexString(SHA256.HashData(f)).Equals(sha256, StringComparison.OrdinalIgnoreCase) ? null : "The download isn't the OpenRGB this module was made with, so it wasn't used.";
    }

    // ------------------------------------------------------------------ running it

    /// <summary>Its settings: every kind of device it knows, on only when it is wanted.</summary>
    public static string Settings(int port)
    {
        using var names = new StreamReader(typeof(OpenRgbProgram).Assembly.GetManifestResourceStream("openrgb-detectors.txt")!);
        var detectors = names.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(n => n.TrimEnd('\r')).Distinct().ToDictionary(n => n, n => Wanted.Contains(n));
        return JsonSerializer.Serialize(new
        {
            Detectors = new { detectors },
            Server = new { all_controllers = false, default_host = "127.0.0.1", default_port = port, legacy_workaround = false },
        });
    }

    public int? Port()
    {
        lock (_gate)
        {
            if (_process is { HasExited: false }) return _port;
            Problem = "";
            if (!Here) { Problem = "OpenRGB isn't here yet."; return null; }
            try
            {
                _port = FreePort();
                var config = Path.Combine(_folder, "config");
                Directory.CreateDirectory(config);
                File.WriteAllText(Path.Combine(config, "OpenRGB.json"), Settings(_port));
                var start = new ProcessStartInfo(Program) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(Program)! };
                foreach (var a in new[] { "--server", "--server-host", "127.0.0.1", "--server-port", _port.ToString(), "--noautoconnect", "--config", config }) start.ArgumentList.Add(a);
                // Its log goes to the user's AppData whatever --config says; this keeps that in the module's folder too.
                start.Environment["APPDATA"] = _folder;
                _process?.Dispose();
                _process = Process.Start(start)!;
                CloseWithUs.Add(_process);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or SocketException)
            {
                Problem = "OpenRGB couldn't start: " + ex.Message;
                return null;
            }
            var until = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < until && !_process.HasExited)
            {
                try { using var t = new TcpClient(); t.Connect(IPAddress.Loopback, _port); return _port; }
                catch (SocketException) { Thread.Sleep(200); }
            }
            Problem = _process.HasExited ? "OpenRGB closed as soon as it started." : "OpenRGB started but didn't answer.";
            Stop();
            return null;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            try { if (_process is { HasExited: false }) { _process.Kill(); _process.WaitForExit(3000); } } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            _process?.Dispose();
            _process = null;
        }
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try { return ((IPEndPoint)l.LocalEndpoint).Port; } finally { l.Stop(); }
    }
}

/// <summary>Windows closes the programs added here when HashBoard ends, however it ends.</summary>
static class CloseWithUs
{
    [StructLayout(LayoutKind.Sequential)]
    struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinSet, MaxSet;
        public uint Active;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6;
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObjectW(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool SetInformationJobObject(IntPtr job, int kind, ref Limits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    static readonly IntPtr Job = Make();

    static IntPtr Make()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        var limits = new Limits { Flags = 0x2000 };                 // close them when the job's last handle goes: ours
        return job != IntPtr.Zero && SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<Limits>()) ? job : IntPtr.Zero;
    }

    public static void Add(Process p)
    {
        if (Job == IntPtr.Zero || !AssignProcessToJobObject(Job, p.Handle)) Board.Host.Log("lights: OpenRGB may stay open after HashBoard closes (" + Marshal.GetLastWin32Error() + ")");
    }
}

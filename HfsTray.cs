using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace HfsTray
{
    internal static class Program
    {
        private const int AF_INET = 2;
        private const int AF_INET6 = 23;
        private const int TCP_TABLE_OWNER_PID_LISTENER = 3;
        private const uint MIB_TCP_STATE_LISTEN = 2;

        private static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly string HfsExe = Path.Combine(BaseDir, "hfs.exe");
        private static readonly string ConfigPath = Path.Combine(BaseDir, "config.yaml");
        private static readonly string ShortcutPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            "HFS Tray.lnk"
        );

        private static NotifyIcon _notifyIcon;
        private static ContextMenuStrip _menu;
        private static ToolStripMenuItem _statusItem;
        private static ToolStripMenuItem _startItem;
        private static ToolStripMenuItem _stopItem;
        private static ToolStripMenuItem _startupItem;
        private static ToolStripSeparator _endpointsStartSep;
        private static ToolStripSeparator _endpointsEndSep;
        private static readonly List<ToolStripItem> _dynamicEndpointItems = new List<ToolStripItem>();
        private static string _lastEndpointSignature = string.Empty;
        private static System.Windows.Forms.Timer _timer;

        private struct HfsConfig
        {
            public int? Port;
            public int? HttpsPort;
            public bool ForceHttps;
        }

        private sealed class HfsEndpoint
        {
            public bool IsHttps;
            public int Port;

            public string Scheme
            {
                get { return IsHttps ? "https" : "http"; }
            }

            public string Label
            {
                get { return string.Format("{0} {1}", IsHttps ? "HTTPS" : "HTTP", Port); }
            }

            public string AdminUrl
            {
                get { return string.Format("{0}://localhost:{1}/~/admin/", Scheme, Port); }
            }

            public string FrontendUrl
            {
                get { return string.Format("{0}://localhost:{1}", Scheme, Port); }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCPROW_OWNER_PID
        {
            public uint state;
            public uint localAddr;
            public uint localPort;
            public uint remoteAddr;
            public uint remotePort;
            public uint owningPid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCP6ROW_OWNER_PID
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] localAddr;
            public uint localScopeId;
            public uint localPort;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] remoteAddr;
            public uint remoteScopeId;
            public uint remotePort;
            public uint state;
            public uint owningPid;
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(
            IntPtr pTcpTable,
            ref int dwOutBufLen,
            bool sort,
            int ipVersion,
            int tblClass,
            int reserved
        );

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\HFS_Tray_Manager_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                _notifyIcon = new NotifyIcon
                {
                    Icon = File.Exists(HfsExe)
                        ? Icon.ExtractAssociatedIcon(HfsExe)
                        : SystemIcons.Application,
                    Visible = true
                };

                _menu = BuildContextMenu();
                _menu.Opening += (s, e) => UpdateTrayState(true);
                _notifyIcon.ContextMenuStrip = _menu;

                _notifyIcon.DoubleClick += (s, e) => OpenDefaultAdmin();

                _timer = new System.Windows.Forms.Timer { Interval = 3000 };
                _timer.Tick += (s, e) => UpdateTrayState(false);
                _timer.Start();

                StartHfsServer();
                WaitForHfsListeningPorts(1500);
                UpdateTrayState(true);

                if (IsHfsRunning())
                {
                    bool dummy;
                    var endpoints = GetActiveEndpoints(out dummy);
                    _notifyIcon.ShowBalloonTip(
                        3000,
                        "HFS Tray Manager",
                        string.Format("HFS started in background ({0})", FormatEndpointSummary(endpoints)),
                        ToolTipIcon.Info
                    );
                }

                Application.Run();
                GC.KeepAlive(mutex);
            }
        }

        private static ContextMenuStrip BuildContextMenu()
        {
            var menu = new ContextMenuStrip();

            var titleItem = new ToolStripMenuItem("HFS Tray Manager")
            {
                Enabled = false,
                Font = new Font(menu.Font, FontStyle.Bold)
            };

            _statusItem = new ToolStripMenuItem { Enabled = false };

            _startItem = new ToolStripMenuItem("Start HFS");
            _startItem.Click += (s, e) =>
            {
                StartHfsServer();
                WaitForHfsListeningPorts(1500);
                UpdateTrayState(true);
            };

            _stopItem = new ToolStripMenuItem("Stop HFS");
            _stopItem.Click += (s, e) =>
            {
                StopHfsServer();
                Thread.Sleep(300);
                UpdateTrayState(true);
            };

            _endpointsStartSep = new ToolStripSeparator();
            _endpointsEndSep = new ToolStripSeparator();

            _startupItem = new ToolStripMenuItem("Run at Startup");
            _startupItem.Click += (s, e) =>
            {
                ToggleStartupShortcut();
                UpdateTrayState(false);
            };

            var exitOnlyItem = new ToolStripMenuItem("Exit Tray Only");
            exitOnlyItem.Click += (s, e) => ExitTray(false);

            var exitAllItem = new ToolStripMenuItem("Stop HFS and Exit");
            exitAllItem.Click += (s, e) => ExitTray(true);

            menu.Items.Add(titleItem);
            menu.Items.Add(_statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_startItem);
            menu.Items.Add(_stopItem);
            menu.Items.Add(_endpointsStartSep);
            menu.Items.Add(_endpointsEndSep);
            menu.Items.Add(_startupItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitOnlyItem);
            menu.Items.Add(exitAllItem);

            return menu;
        }

        private static HfsConfig ReadHfsConfig()
        {
            var cfg = new HfsConfig();
            if (!File.Exists(ConfigPath))
            {
                return cfg;
            }

            foreach (var line in File.ReadAllLines(ConfigPath))
            {
                var portMatch = Regex.Match(line, @"^\s*port\s*:\s*(-?\d+)");
                int val;
                if (portMatch.Success && int.TryParse(portMatch.Groups[1].Value, out val))
                {
                    cfg.Port = val;
                    continue;
                }

                var httpsMatch = Regex.Match(line, @"^\s*https_port\s*:\s*(-?\d+)");
                if (httpsMatch.Success && int.TryParse(httpsMatch.Groups[1].Value, out val))
                {
                    cfg.HttpsPort = val;
                    continue;
                }

                var forceMatch = Regex.Match(line, @"^\s*force_https\s*:\s*(true|false)", RegexOptions.IgnoreCase);
                if (forceMatch.Success)
                {
                    cfg.ForceHttps = string.Equals(forceMatch.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
                }
            }

            return cfg;
        }

        private static HashSet<int> GetHfsProcessIds()
        {
            var pids = new HashSet<int>();
            var procs = Process.GetProcessesByName("hfs");
            try
            {
                foreach (var p in procs)
                {
                    pids.Add(p.Id);
                }
            }
            finally
            {
                foreach (var p in procs)
                {
                    p.Dispose();
                }
            }
            return pids;
        }

        private static List<int> GetHfsListeningPorts()
        {
            var pids = GetHfsProcessIds();
            var ports = new SortedSet<int>();
            if (pids.Count == 0)
            {
                return new List<int>();
            }

            CollectTcpListeningPorts(AF_INET, pids, ports);
            CollectTcpListeningPorts(AF_INET6, pids, ports);

            return new List<int>(ports);
        }

        private static void CollectTcpListeningPorts(int ipVersion, HashSet<int> targetPids, SortedSet<int> ports)
        {
            int bufferSize = 0;
            uint result = GetExtendedTcpTable(IntPtr.Zero, ref bufferSize, false, ipVersion, TCP_TABLE_OWNER_PID_LISTENER, 0);
            if (bufferSize <= 0)
            {
                return;
            }

            IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
            try
            {
                result = GetExtendedTcpTable(buffer, ref bufferSize, false, ipVersion, TCP_TABLE_OWNER_PID_LISTENER, 0);
                if (result != 0)
                {
                    return;
                }

                int rowCount = Marshal.ReadInt32(buffer);
                IntPtr rowPtr = IntPtr.Add(buffer, 4);
                int rowSize = ipVersion == AF_INET
                    ? Marshal.SizeOf(typeof(MIB_TCPROW_OWNER_PID))
                    : Marshal.SizeOf(typeof(MIB_TCP6ROW_OWNER_PID));

                for (int i = 0; i < rowCount; i++)
                {
                    if (ipVersion == AF_INET)
                    {
                        var row = (MIB_TCPROW_OWNER_PID)Marshal.PtrToStructure(rowPtr, typeof(MIB_TCPROW_OWNER_PID));
                        if (row.state == MIB_TCP_STATE_LISTEN && targetPids.Contains((int)row.owningPid))
                        {
                            int port = (ushort)IPAddress.NetworkToHostOrder((short)(row.localPort & 0xFFFF));
                            if (port > 0)
                            {
                                ports.Add(port);
                            }
                        }
                    }
                    else
                    {
                        var row6 = (MIB_TCP6ROW_OWNER_PID)Marshal.PtrToStructure(rowPtr, typeof(MIB_TCP6ROW_OWNER_PID));
                        if (row6.state == MIB_TCP_STATE_LISTEN && targetPids.Contains((int)row6.owningPid))
                        {
                            int port = (ushort)IPAddress.NetworkToHostOrder((short)(row6.localPort & 0xFFFF));
                            if (port > 0)
                            {
                                ports.Add(port);
                            }
                        }
                    }

                    rowPtr = IntPtr.Add(rowPtr, rowSize);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static List<HfsEndpoint> GetActiveEndpoints(out bool running)
        {
            running = IsHfsRunning();
            HfsConfig cfg = ReadHfsConfig();
            var endpoints = new List<HfsEndpoint>();

            if (running)
            {
                List<int> listeningPorts = GetHfsListeningPorts();
                foreach (int port in listeningPorts)
                {
                    bool isHttps = cfg.HttpsPort.HasValue
                        ? (port == cfg.HttpsPort.Value)
                        : (port == 443 && (!cfg.Port.HasValue || cfg.Port.Value != 443));

                    endpoints.Add(new HfsEndpoint
                    {
                        IsHttps = isHttps,
                        Port = port
                    });
                }
            }

            if (endpoints.Count == 0)
            {
                if (!cfg.Port.HasValue || cfg.Port.Value > 0)
                {
                    endpoints.Add(new HfsEndpoint
                    {
                        IsHttps = false,
                        Port = cfg.Port.HasValue ? cfg.Port.Value : 80
                    });
                }

                if (cfg.HttpsPort.HasValue && cfg.HttpsPort.Value > 0)
                {
                    endpoints.Add(new HfsEndpoint
                    {
                        IsHttps = true,
                        Port = cfg.HttpsPort.Value
                    });
                }

                if (endpoints.Count == 0)
                {
                    endpoints.Add(new HfsEndpoint
                    {
                        IsHttps = false,
                        Port = 80
                    });
                }
            }

            endpoints.Sort((a, b) =>
            {
                if (a.IsHttps != b.IsHttps)
                {
                    if (cfg.ForceHttps)
                    {
                        return a.IsHttps ? -1 : 1;
                    }
                    return a.IsHttps ? 1 : -1;
                }
                return a.Port.CompareTo(b.Port);
            });

            return endpoints;
        }

        private static string FormatEndpointSummary(List<HfsEndpoint> endpoints)
        {
            var parts = new List<string>();
            foreach (var ep in endpoints)
            {
                parts.Add(ep.Label);
            }
            return string.Join(", ", parts.ToArray());
        }

        private static string BuildEndpointSignature(List<HfsEndpoint> endpoints)
        {
            var parts = new List<string>();
            foreach (var ep in endpoints)
            {
                parts.Add((ep.IsHttps ? "S:" : "H:") + ep.Port);
            }
            return string.Join("|", parts.ToArray());
        }

        private static void RebuildEndpointMenuItems(List<HfsEndpoint> endpoints)
        {
            string signature = BuildEndpointSignature(endpoints);
            if (signature == _lastEndpointSignature)
            {
                return;
            }
            _lastEndpointSignature = signature;

            foreach (var item in _dynamicEndpointItems)
            {
                _menu.Items.Remove(item);
                item.Dispose();
            }
            _dynamicEndpointItems.Clear();

            int insertIndex = _menu.Items.IndexOf(_endpointsStartSep) + 1;

            foreach (var ep in endpoints)
            {
                string url = ep.AdminUrl;
                var adminItem = new ToolStripMenuItem(string.Format("Open Admin ({0})", ep.Label));
                adminItem.Click += (s, e) => OpenUrl(url);
                _menu.Items.Insert(insertIndex++, adminItem);
                _dynamicEndpointItems.Add(adminItem);
            }

            var midSep = new ToolStripSeparator();
            _menu.Items.Insert(insertIndex++, midSep);
            _dynamicEndpointItems.Add(midSep);

            foreach (var ep in endpoints)
            {
                string url = ep.FrontendUrl;
                var frontendItem = new ToolStripMenuItem(string.Format("Open Frontend ({0})", ep.Label));
                frontendItem.Click += (s, e) => OpenUrl(url);
                _menu.Items.Insert(insertIndex++, frontendItem);
                _dynamicEndpointItems.Add(frontendItem);
            }
        }

        private static void OpenDefaultAdmin()
        {
            bool dummy;
            var endpoints = GetActiveEndpoints(out dummy);
            if (endpoints.Count > 0)
            {
                OpenUrl(endpoints[0].AdminUrl);
            }
        }

        private static void WaitForHfsListeningPorts(int maxWaitMs)
        {
            int elapsed = 0;
            while (elapsed < maxWaitMs)
            {
                if (!IsHfsRunning())
                {
                    return;
                }
                if (GetHfsListeningPorts().Count > 0)
                {
                    return;
                }
                Thread.Sleep(150);
                elapsed += 150;
            }
        }

        private static bool IsHfsRunning()
        {
            var procs = Process.GetProcessesByName("hfs");
            try
            {
                return procs.Length > 0;
            }
            finally
            {
                foreach (var p in procs)
                {
                    p.Dispose();
                }
            }
        }

        private static void StartHfsServer()
        {
            if (IsHfsRunning())
            {
                return;
            }

            if (!File.Exists(HfsExe))
            {
                MessageBox.Show("hfs.exe not found: " + HfsExe, "HFS Tray Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = HfsExe,
                Arguments = "--open_browser_at_start false",
                WorkingDirectory = BaseDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);
        }

        private static void StopHfsServer()
        {
            foreach (var proc in Process.GetProcessesByName("hfs"))
            {
                try
                {
                    proc.Kill();
                }
                catch
                {
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }

        private static void UpdateTrayState(bool forceMenuRebuild)
        {
            bool running;
            List<HfsEndpoint> endpoints = GetActiveEndpoints(out running);

            if (running)
            {
                string summary = FormatEndpointSummary(endpoints);
                string trayText = string.Format("HFS Tray ({0})", summary);
                if (trayText.Length > 63)
                {
                    trayText = trayText.Substring(0, 60) + "...";
                }
                _notifyIcon.Text = trayText;
                _statusItem.Text = string.Format("Status: Running ({0})", summary);
                _startItem.Enabled = false;
                _stopItem.Enabled = true;
            }
            else
            {
                _notifyIcon.Text = "HFS Tray Manager (Stopped)";
                _statusItem.Text = "Status: Stopped";
                _startItem.Enabled = true;
                _stopItem.Enabled = false;
            }

            if (forceMenuRebuild || (_menu != null && !_menu.Visible))
            {
                RebuildEndpointMenuItems(endpoints);
            }

            _startupItem.Checked = File.Exists(ShortcutPath);
        }

        private static void ToggleStartupShortcut()
        {
            if (File.Exists(ShortcutPath))
            {
                try
                {
                    File.Delete(ShortcutPath);
                }
                catch
                {
                }
                return;
            }

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
            {
                return;
            }

            object shell = Activator.CreateInstance(shellType);
            object shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { ShortcutPath }
            );

            Type shortcutType = shortcut.GetType();
            shortcutType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { Application.ExecutablePath });
            shortcutType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { BaseDir });
            if (File.Exists(HfsExe))
            {
                shortcutType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { HfsExe + ",0" });
            }
            shortcutType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch
            {
            }
        }

        private static void ExitTray(bool stopHfs)
        {
            if (stopHfs)
            {
                StopHfsServer();
            }

            _timer.Stop();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            Application.Exit();
        }
    }
}

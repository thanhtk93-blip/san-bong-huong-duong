using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Sân bóng Hướng Dương")]
[assembly: AssemblyProduct("Sân bóng Hướng Dương - Quản lý sân & Bán hàng")]
[assembly: AssemblyVersion("3.1.3.0")]
[assembly: AssemblyFileVersion("3.1.3.0")]

namespace SanBongHuongDuong
{
    static class Program
    {
        const string AppVersion = "3.1.3";
        const string VersionJsonUrl = "https://raw.githubusercontent.com/thanhtk93-blip/san-bong-huong-duong/main/version.json";
        const string LatestReleaseApiUrl = "https://api.github.com/repos/thanhtk93-blip/san-bong-huong-duong/releases/latest";
        const string AllowedReleasePrefix = "https://github.com/thanhtk93-blip/san-bong-huong-duong/";
        static Mutex _mutex;
        static readonly object DataLock = new object();
        static byte[] _htmlBytes;
        static byte[] _iconPngBytes;
        static byte[] _manifestBytes;
        static byte[] _sbJsBytes;
        static string _dataDir;
        static string _dataFile;
        static string _backupDir;
        static string _portFile;
        static int _port = 8888;
        static long _version = 1;
        static TcpListener _listener;
        static volatile bool _running = true;
        static NotifyIcon _tray;
        static SynchronizationContext _uiCtx;

        [STAThread]
        static void Main(string[] args)
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288; } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool noLaunch = false;
            bool isUpdated = false;
            int preferredPort = 8888;
            foreach (string a in args)
            {
                if (a == "--no-launch") noLaunch = true;
                if (a == "--updated") isUpdated = true;
                if (a.StartsWith("--port=")) int.TryParse(a.Substring(7), out preferredPort);
            }

            _portFile = Path.Combine(Path.GetTempPath(), "sanbong_huongduong.port");

            bool createdNew = false;
            int retries = isUpdated ? 30 : 1;
            for (int i = 0; i < retries; i++)
            {
                _mutex = new Mutex(true, "Local\\SanBongHuongDuong_App_v1", out createdNew);
                if (createdNew) break;
                _mutex.Dispose();
                if (i + 1 < retries) Thread.Sleep(250);
            }
            if (!createdNew)
            {
                int existingPort = ReadRunningPort();
                if (TryStopOlderRunningInstance(existingPort))
                {
                    for (int i = 0; i < 24; i++)
                    {
                        _mutex = new Mutex(true, "Local\\SanBongHuongDuong_App_v1", out createdNew);
                        if (createdNew) break;
                        _mutex.Dispose();
                        Thread.Sleep(250);
                    }
                }
                if (!createdNew)
                {
                    if (!noLaunch) OpenAppWindow(existingPort);
                    return;
                }
            }

            try
            {
                LoadEmbeddedHtml();
                InitDataDir();
                CreateDesktopShortcut(false);
                StartServer(preferredPort);
                try { File.WriteAllText(_portFile, _port.ToString()); } catch { }

                Application.Run(new TrayAppContext(noLaunch));
            }
            catch (Exception ex)
            {
                MessageBox.Show("Không thể khởi động phần mềm:\n" + ex.Message,
                    "Sân bóng Hướng Dương", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                StopServer();
                try { if (File.Exists(_portFile)) File.Delete(_portFile); } catch { }
                try { _mutex.ReleaseMutex(); } catch { }
                _mutex.Dispose();
            }
        }

        class TrayAppContext : ApplicationContext
        {
            public TrayAppContext(bool noLaunch)
            {
                _uiCtx = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

                Icon appIcon = null;
                try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
                if (appIcon == null) appIcon = CreateFallbackIcon();

                ContextMenuStrip menu = new ContextMenuStrip();

                ToolStripMenuItem openItem = new ToolStripMenuItem("🌻 Mở Sân bóng Hướng Dương");
                openItem.Font = new Font(openItem.Font, FontStyle.Bold);
                openItem.Click += (s, e) => OpenAppWindow(_port);
                menu.Items.Add(openItem);

                ToolStripMenuItem copyItem = new ToolStripMenuItem("📱 Copy link kết nối điện thoại");
                copyItem.Click += (s, e) => CopyLanUrl();
                menu.Items.Add(copyItem);

                ToolStripMenuItem folderItem = new ToolStripMenuItem("📁 Mở thư mục dữ liệu");
                folderItem.Click += (s, e) =>
                {
                    try { Process.Start("explorer.exe", _dataDir); } catch { }
                };
                menu.Items.Add(folderItem);

                ToolStripMenuItem shortcutItem = new ToolStripMenuItem("🖥️ Tạo icon ngoài Desktop");
                shortcutItem.Click += (s, e) =>
                {
                    bool ok = CreateDesktopShortcut(true);
                    if (_tray != null)
                        _tray.ShowBalloonTip(3000, "Biểu tượng Desktop",
                            ok ? "Đã tạo biểu tượng Sân bóng Hướng Dương ngoài màn hình Desktop!" : "Không thể tạo biểu tượng ngoài Desktop.",
                            ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
                };
                menu.Items.Add(shortcutItem);

                menu.Items.Add(new ToolStripSeparator());

                ToolStripMenuItem exitItem = new ToolStripMenuItem("⏻ Thoát phần mềm");
                exitItem.Click += (s, e) =>
                {
                    if (MessageBox.Show("Thoát phần mềm Sân bóng Hướng Dương?\n(Các điện thoại đang kết nối Wi-Fi sẽ ngừng đồng bộ)",
                        "Xác nhận thoát", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        ExitApp();
                    }
                };
                menu.Items.Add(exitItem);

                _tray = new NotifyIcon();
                _tray.Icon = appIcon;
                _tray.Text = "Sân bóng Hướng Dương (Cổng " + _port + ")";
                _tray.ContextMenuStrip = menu;
                _tray.Visible = true;
                _tray.DoubleClick += (s, e) => OpenAppWindow(_port);

                if (!noLaunch)
                {
                    OpenAppWindow(_port);
                    _tray.ShowBalloonTip(3500, "Sân bóng Hướng Dương đang chạy",
                        "Bấm đúp biểu tượng ở khay hệ thống để mở lại bất cứ lúc nào.", ToolTipIcon.Info);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _tray != null)
                {
                    _tray.Visible = false;
                    _tray.Dispose();
                    _tray = null;
                }
                base.Dispose(disposing);
            }
        }

        static void ExitApp()
        {
            _running = false;
            if (_uiCtx != null)
                _uiCtx.Post(_ =>
                {
                    if (_tray != null) _tray.Visible = false;
                    Application.Exit();
                }, null);
            else
                Application.Exit();
        }

        static void CopyLanUrl()
        {
            List<string> ips = GetLanIPs();
            string ip = ips.Count > 0 ? ips[0] : "127.0.0.1";
            string url = "http://" + ip + ":" + _port;
            try
            {
                Clipboard.SetText(url);
                if (_tray != null)
                    _tray.ShowBalloonTip(3000, "Đã copy link điện thoại",
                        url + "\nMở bằng điện thoại chung Wi-Fi để đồng bộ.", ToolTipIcon.Info);
            }
            catch { }
        }

        static Icon CreateFallbackIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.FromArgb(22, 163, 74));
                using (Brush y = new SolidBrush(Color.FromArgb(250, 204, 21)))
                    g.FillEllipse(y, 5, 5, 22, 22);
                using (Brush b = new SolidBrush(Color.FromArgb(113, 63, 18)))
                    g.FillEllipse(b, 11, 11, 10, 10);
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        static void LoadEmbeddedHtml()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("index.html"))
            {
                if (s == null) throw new Exception("Không tìm thấy tài nguyên giao diện (index.html).");
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    _htmlBytes = ms.ToArray();
                }
            }
            using (Stream s = asm.GetManifestResourceStream("apple-touch-icon.png"))
            {
                if (s != null)
                {
                    using (MemoryStream ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        _iconPngBytes = ms.ToArray();
                    }
                }
            }
            using (Stream s = asm.GetManifestResourceStream("supabase.min.js"))
            {
                if (s != null)
                {
                    using (MemoryStream ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        _sbJsBytes = ms.ToArray();
                    }
                }
            }
            string manifest = "{\"name\":\"Sân bóng Hướng Dương\",\"short_name\":\"Hướng Dương\",\"start_url\":\"./\",\"display\":\"standalone\",\"background_color\":\"#f4f6f9\",\"theme_color\":\"#16a34a\",\"icons\":[{\"src\":\"./apple-touch-icon.png\",\"sizes\":\"180x180\",\"type\":\"image/png\"}]}";
            _manifestBytes = Encoding.UTF8.GetBytes(manifest);
        }

        static void InitDataDir()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            if (CanWriteToDir(exeDir))
            {
                _dataDir = exeDir.TrimEnd('\\');
            }
            else
            {
                _dataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SanBongHuongDuong");
                Directory.CreateDirectory(_dataDir);
            }

            _dataFile = Path.Combine(_dataDir, "san-bong-data.json");
            _backupDir = Path.Combine(_dataDir, "backups");
            try { Directory.CreateDirectory(_backupDir); } catch { }

            if (File.Exists(_dataFile))
                _version = DateTime.UtcNow.Ticks / 10000;
        }

        static bool CanWriteToDir(string dir)
        {
            try
            {
                string test = Path.Combine(dir, ".write_test_" + Process.GetCurrentProcess().Id);
                File.WriteAllText(test, "ok");
                File.Delete(test);
                return true;
            }
            catch { return false; }
        }

        static bool TryStopOlderRunningInstance(int port)
        {
            try
            {
                string runningVer = null;
                using (WebClient wc = new WebClient())
                {
                    wc.Encoding = Encoding.UTF8;
                    string info = wc.DownloadString("http://127.0.0.1:" + port + "/api/info?t=" + DateTime.UtcNow.Ticks);
                    runningVer = ExtractJsonString(info, "appVersion");
                }
                if (!string.IsNullOrEmpty(runningVer) && CompareVersions(AppVersion, runningVer) <= 0)
                    return false;

                using (WebClient wc = new WebClient())
                {
                    wc.UploadString("http://127.0.0.1:" + port + "/api/shutdown", "POST", "");
                }
                return true;
            }
            catch { return false; }
        }

        static int ReadRunningPort()
        {
            try
            {
                if (File.Exists(_portFile))
                {
                    int p;
                    if (int.TryParse(File.ReadAllText(_portFile).Trim(), out p) && p > 0)
                        return p;
                }
            }
            catch { }
            return 8888;
        }

        static void OpenAppWindow(int port)
        {
            string url = "http://127.0.0.1:" + port;
            string[] candidates = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            };

            foreach (string browser in candidates)
            {
                if (!string.IsNullOrEmpty(browser) && File.Exists(browser))
                {
                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo();
                        psi.FileName = browser;
                        psi.Arguments = "--app=" + url + " --window-size=1280,820";
                        psi.UseShellExecute = false;
                        Process.Start(psi);
                        return;
                    }
                    catch { }
                }
            }

            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        static void StartServer(int startPort)
        {
            Exception lastErr = null;
            for (int p = startPort; p < startPort + 20; p++)
            {
                try
                {
                    TcpListener l = new TcpListener(IPAddress.Any, p);
                    l.Start(64);
                    _listener = l;
                    _port = p;
                    Thread t = new Thread(AcceptLoop);
                    t.IsBackground = true;
                    t.Start();
                    return;
                }
                catch (Exception ex) { lastErr = ex; }
            }
            throw new Exception("Không mở được cổng mạng cục bộ.", lastErr);
        }

        static void StopServer()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
        }

        static void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        static void HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 10000;
                    client.SendTimeout = 10000;
                    NetworkStream stream = client.GetStream();

                    string method, path;
                    byte[] body;
                    if (!ReadHttpRequest(stream, out method, out path, out body))
                        return;

                    int q = path.IndexOf('?');
                    if (q >= 0) path = path.Substring(0, q);

                    IPEndPoint remote = client.Client.RemoteEndPoint as IPEndPoint;
                    bool isLoopback = remote != null && IPAddress.IsLoopback(remote.Address);

                    if (method == "GET" && (path == "/" || path == "/index.html"))
                    {
                        SendResponse(stream, 200, "text/html; charset=utf-8", _htmlBytes);
                    }
                    else if (method == "GET" && path == "/apple-touch-icon.png" && _iconPngBytes != null)
                    {
                        SendResponse(stream, 200, "image/png", _iconPngBytes);
                    }
                    else if (method == "GET" && path == "/manifest.json" && _manifestBytes != null)
                    {
                        SendResponse(stream, 200, "application/manifest+json; charset=utf-8", _manifestBytes);
                    }
                    else if (method == "GET" && path == "/supabase.min.js" && _sbJsBytes != null)
                    {
                        SendResponse(stream, 200, "application/javascript; charset=utf-8", _sbJsBytes);
                    }
                    else if (method == "GET" && path == "/api/info")
                    {
                        List<string> ips = GetLanIPs();
                        StringBuilder sb = new StringBuilder();
                        sb.Append("{\"mode\":\"app\",\"appVersion\":\"").Append(AppVersion).Append("\",\"port\":").Append(_port);
                        sb.Append(",\"version\":").Append(Interlocked.Read(ref _version));
                        sb.Append(",\"host\":\"").Append(JsonEsc(Environment.MachineName + ".local")).Append("\"");
                        sb.Append(",\"dataDir\":\"").Append(JsonEsc(_dataDir)).Append("\"");
                        sb.Append(",\"ips\":[");
                        for (int i = 0; i < ips.Count; i++)
                        {
                            if (i > 0) sb.Append(',');
                            sb.Append('"').Append(JsonEsc(ips[i])).Append('"');
                        }
                        sb.Append("]}");
                        SendJson(stream, 200, sb.ToString());
                    }
                    else if (method == "GET" && path == "/api/version")
                    {
                        SendJson(stream, 200, "{\"version\":" + Interlocked.Read(ref _version) + "}");
                    }
                    else if (method == "GET" && path == "/api/data")
                    {
                        string raw = null;
                        long ver;
                        lock (DataLock)
                        {
                            ver = _version;
                            if (File.Exists(_dataFile))
                            {
                                string txt = File.ReadAllText(_dataFile, Encoding.UTF8).Trim();
                                if (txt.StartsWith("{") && txt.EndsWith("}"))
                                    raw = txt;
                            }
                        }
                        string payload = "{\"version\":" + ver + ",\"data\":" + (raw ?? "null") + "}";
                        SendJson(stream, 200, payload);
                    }
                    else if (method == "POST" && path == "/api/data")
                    {
                        string txt = Encoding.UTF8.GetString(body).Trim();
                        if (!txt.StartsWith("{") || !txt.EndsWith("}"))
                        {
                            SendJson(stream, 400, "{\"error\":\"invalid_json\"}");
                            return;
                        }
                        long ver;
                        lock (DataLock)
                        {
                            string tmp = _dataFile + ".tmp";
                            File.WriteAllText(tmp, txt, new UTF8Encoding(false));
                            if (File.Exists(_dataFile))
                            {
                                try { File.Replace(tmp, _dataFile, null); }
                                catch { File.Delete(_dataFile); File.Move(tmp, _dataFile); }
                            }
                            else
                            {
                                File.Move(tmp, _dataFile);
                            }

                            try
                            {
                                string dayFile = Path.Combine(_backupDir, "backup-" + DateTime.Now.ToString("yyyy-MM-dd") + ".json");
                                if (!File.Exists(dayFile) || (DateTime.Now - File.GetLastWriteTime(dayFile)).TotalMinutes >= 10)
                                    File.WriteAllText(dayFile, txt, new UTF8Encoding(false));
                            }
                            catch { }

                            _version++;
                            ver = _version;
                        }
                        SendJson(stream, 200, "{\"ok\":true,\"version\":" + ver + "}");
                    }
                    else if (method == "GET" && path == "/api/check-update")
                    {
                        try
                        {
                            string vjson = null;
                            string v1 = null;
                            try
                            {
                                using (WebClient wc = new WebClient())
                                {
                                    wc.Encoding = Encoding.UTF8;
                                    wc.Headers.Add("User-Agent", "SanBongHuongDuong/" + AppVersion);
                                    vjson = wc.DownloadString(VersionJsonUrl + "?t=" + DateTime.UtcNow.Ticks);
                                    v1 = ExtractJsonString(vjson, "version");
                                }
                            }
                            catch { }

                            try
                            {
                                using (WebClient wc = new WebClient())
                                {
                                    wc.Encoding = Encoding.UTF8;
                                    wc.Headers.Add("User-Agent", "SanBongHuongDuong/" + AppVersion);
                                    string rjson = wc.DownloadString(LatestReleaseApiUrl);
                                    string tag = ExtractJsonString(rjson, "tag_name");
                                    if (!string.IsNullOrEmpty(tag))
                                    {
                                        string v2 = tag.TrimStart('v', 'V');
                                        if (string.IsNullOrEmpty(v1) || CompareVersions(v2, v1) > 0)
                                        {
                                            string bodyTxt = ExtractJsonString(rjson, "body") ?? "";
                                            string pub = ExtractJsonString(rjson, "published_at") ?? "";
                                            if (pub.Length >= 10) pub = pub.Substring(0, 10);
                                            vjson = "{\"version\":\"" + JsonEsc(v2) + "\",\"release_date\":\"" + JsonEsc(pub) +
                                                    "\",\"download_url\":\"https://github.com/thanhtk93-blip/san-bong-huong-duong/releases/latest/download/SanBongHuongDuong.exe\"" +
                                                    ",\"page_url\":\"https://github.com/thanhtk93-blip/san-bong-huong-duong/releases/latest\",\"changelog\":\"" + JsonEsc(bodyTxt) + "\"}";
                                        }
                                    }
                                }
                            }
                            catch { }

                            if (string.IsNullOrEmpty(vjson)) throw new Exception("Không kết nối được máy chủ cập nhật.");
                            SendJson(stream, 200, vjson);
                        }
                        catch (Exception ex)
                        {
                            SendJson(stream, 502, "{\"error\":\"" + JsonEsc(ex.Message) + "\"}");
                        }
                    }
                    else if (method == "POST" && path == "/api/update")
                    {
                        if (!isLoopback)
                        {
                            SendJson(stream, 403, "{\"error\":\"forbidden\"}");
                            return;
                        }
                        try
                        {
                            string txt = Encoding.UTF8.GetString(body);
                            string dlUrl = ExtractJsonString(txt, "download_url");
                            if (string.IsNullOrEmpty(dlUrl) || !dlUrl.StartsWith(AllowedReleasePrefix, StringComparison.OrdinalIgnoreCase))
                            {
                                SendJson(stream, 400, "{\"error\":\"invalid_download_url\"}");
                                return;
                            }
                            string exePath = Application.ExecutablePath;
                            string newPath = exePath + ".new";
                            using (WebClient wc = new WebClient())
                            {
                                wc.Headers.Add("User-Agent", "SanBongHuongDuong/" + AppVersion);
                                byte[] bin = wc.DownloadData(dlUrl);
                                if (bin == null || bin.Length < 50000 || bin[0] != 0x4D || bin[1] != 0x5A)
                                    throw new Exception("File tải về không hợp lệ.");
                                File.WriteAllBytes(newPath, bin);
                            }
                            string batPath = Path.Combine(Path.GetTempPath(), "sb_upd_" + Process.GetCurrentProcess().Id + ".cmd");
                            string bat = "@echo off\r\n" +
                                         "chcp 65001 >nul\r\n" +
                                         "timeout /t 1 /nobreak >nul\r\n" +
                                         ":loop\r\n" +
                                         "move /y \"" + newPath + "\" \"" + exePath + "\" >nul 2>&1\r\n" +
                                         "if errorlevel 1 (\r\n" +
                                         "  timeout /t 1 /nobreak >nul\r\n" +
                                         "  goto loop\r\n" +
                                         ")\r\n" +
                                         "start \"\" \"" + exePath + "\" --updated --no-launch\r\n" +
                                         "del \"%~f0\" >nul 2>&1\r\n";
                            File.WriteAllText(batPath, bat, new UTF8Encoding(false));
                            SendJson(stream, 200, "{\"ok\":true}");
                            ThreadPool.QueueUserWorkItem(_ =>
                            {
                                Thread.Sleep(300);
                                try
                                {
                                    ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c \"" + batPath + "\"");
                                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                                    psi.CreateNoWindow = true;
                                    psi.UseShellExecute = false;
                                    Process.Start(psi);
                                }
                                catch { }
                                ExitApp();
                            });
                        }
                        catch (Exception ex)
                        {
                            SendJson(stream, 500, "{\"ok\":false,\"error\":\"" + JsonEsc(ex.Message) + "\"}");
                        }
                    }
                    else if (method == "POST" && path == "/api/shortcut")
                    {
                        if (!isLoopback)
                        {
                            SendJson(stream, 403, "{\"error\":\"forbidden\"}");
                            return;
                        }
                        bool ok = CreateDesktopShortcut(true);
                        SendJson(stream, ok ? 200 : 500, "{\"ok\":" + (ok ? "true" : "false") + "}");
                    }
                    else if (method == "POST" && path == "/api/shutdown")
                    {
                        if (!isLoopback)
                        {
                            SendJson(stream, 403, "{\"error\":\"forbidden\"}");
                            return;
                        }
                        SendJson(stream, 200, "{\"ok\":true}");
                        ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(250); ExitApp(); });
                    }
                    else if (path == "/favicon.ico")
                    {
                        SendResponse(stream, 204, "image/x-icon", new byte[0]);
                    }
                    else
                    {
                        SendJson(stream, 404, "{\"error\":\"not_found\"}");
                    }
                }
                catch { }
            }
        }

        static bool ReadHttpRequest(NetworkStream stream, out string method, out string path, out byte[] body)
        {
            method = null; path = null; body = new byte[0];
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[8192];
                int headerEnd = -1;
                while (headerEnd < 0)
                {
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) return false;
                    ms.Write(buf, 0, n);
                    if (ms.Length > 65536) return false;
                    byte[] arr = ms.GetBuffer();
                    int len = (int)ms.Length;
                    for (int i = 0; i <= len - 4; i++)
                    {
                        if (arr[i] == 13 && arr[i + 1] == 10 && arr[i + 2] == 13 && arr[i + 3] == 10)
                        {
                            headerEnd = i + 4;
                            break;
                        }
                    }
                }

                byte[] all = ms.ToArray();
                string headerText = Encoding.ASCII.GetString(all, 0, headerEnd - 4);
                string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0) return false;

                string[] reqLine = lines[0].Split(' ');
                if (reqLine.Length < 2) return false;
                method = reqLine[0].ToUpperInvariant();
                path = reqLine[1];

                int contentLength = 0;
                for (int i = 1; i < lines.Length; i++)
                {
                    int idx = lines[i].IndexOf(':');
                    if (idx > 0 && lines[i].Substring(0, idx).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(lines[i].Substring(idx + 1).Trim(), out contentLength);
                }

                if (contentLength < 0 || contentLength > 20 * 1024 * 1024) return false;
                if (contentLength == 0) return true;

                body = new byte[contentLength];
                int already = all.Length - headerEnd;
                int copied = Math.Min(already, contentLength);
                if (copied > 0) Buffer.BlockCopy(all, headerEnd, body, 0, copied);

                while (copied < contentLength)
                {
                    int n = stream.Read(body, copied, contentLength - copied);
                    if (n <= 0) return false;
                    copied += n;
                }
                return true;
            }
        }

        static void SendJson(NetworkStream stream, int code, string json)
        {
            SendResponse(stream, code, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
        }

        static void SendResponse(NetworkStream stream, int code, string contentType, byte[] data)
        {
            string status = code == 200 ? "OK" : code == 204 ? "No Content" : code == 400 ? "Bad Request" : code == 403 ? "Forbidden" : "Not Found";
            string headers = "HTTP/1.1 " + code + " " + status + "\r\n" +
                             "Content-Type: " + contentType + "\r\n" +
                             "Content-Length: " + data.Length + "\r\n" +
                             "Cache-Control: no-store, no-cache\r\n" +
                             "Connection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(headers);
            stream.Write(hb, 0, hb.Length);
            if (data.Length > 0) stream.Write(data, 0, data.Length);
            stream.Flush();
        }

        static bool CreateDesktopShortcut(bool force)
        {
            try
            {
                string exePath = Application.ExecutablePath;
                string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (string.IsNullOrEmpty(desktopDir) || !Directory.Exists(desktopDir)) return false;

                string exeDir = Path.GetDirectoryName(exePath) ?? "";
                if (!force && string.Equals(exeDir.TrimEnd('\\'), desktopDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return false;

                string lnkPath = Path.Combine(desktopDir, "Sân bóng Hướng Dương.lnk");
                string markerDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SanBongHuongDuong");
                string markerFile = Path.Combine(markerDir, "shortcut_path.txt");

                if (!force && File.Exists(lnkPath)) return true;
                if (!force && File.Exists(markerFile))
                {
                    string prev = "";
                    try { prev = File.ReadAllText(markerFile, Encoding.UTF8).Trim(); } catch { }
                    if (string.Equals(prev, exePath, StringComparison.OrdinalIgnoreCase)) return false;
                }

                string tmpLnk = Path.Combine(Path.GetTempPath(), "sbhd_shortcut_" + Process.GetCurrentProcess().Id + ".lnk");
                try { if (File.Exists(tmpLnk)) File.Delete(tmpLnk); } catch { }

                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return false;
                object shell = Activator.CreateInstance(shellType);
                object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { tmpLnk });
                Type scType = sc.GetType();
                scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { exePath });
                scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { exeDir });
                scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { exePath + ",0" });
                scType.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "San bong Huong Duong" });
                scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);

                if (!File.Exists(tmpLnk)) return false;
                if (File.Exists(lnkPath)) File.Delete(lnkPath);
                File.Move(tmpLnk, lnkPath);

                try { Directory.CreateDirectory(markerDir); File.WriteAllText(markerFile, exePath, Encoding.UTF8); } catch { }
                return File.Exists(lnkPath);
            }
            catch { return false; }
        }

        static int CompareVersions(string a, string b)
        {
            string[] pa = (a ?? "0").Split('.');
            string[] pb = (b ?? "0").Split('.');
            int n = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                int va = 0, vb = 0;
                if (i < pa.Length) int.TryParse(pa[i], out va);
                if (i < pb.Length) int.TryParse(pb[i], out vb);
                if (va != vb) return va.CompareTo(vb);
            }
            return 0;
        }

        static string ExtractJsonString(string json, string key)
        {
            string pat = "\"" + key + "\"";
            int i = json.IndexOf(pat, StringComparison.Ordinal);
            if (i < 0) return null;
            i = json.IndexOf(':', i + pat.Length);
            if (i < 0) return null;
            i = json.IndexOf('"', i + 1);
            if (i < 0) return null;
            StringBuilder sb = new StringBuilder();
            for (int j = i + 1; j < json.Length; j++)
            {
                char c = json[j];
                if (c == '\\' && j + 1 < json.Length)
                {
                    char nx = json[++j];
                    sb.Append(nx == '/' ? '/' : nx == '"' ? '"' : nx == '\\' ? '\\' : nx);
                }
                else if (c == '"') break;
                else sb.Append(c);
            }
            return sb.ToString();
        }

        static string JsonEsc(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
        }

        static List<string> GetLanIPs()
        {
            List<string> preferred = new List<string>();
            List<string> others = new List<string>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    string nm = (ni.Name + " " + ni.Description).ToLowerInvariant();
                    bool isVirtual = nm.Contains("virtual") || nm.Contains("vmware") || nm.Contains("vbox") ||
                                     nm.Contains("vethernet") || nm.Contains("wsl") || nm.Contains("hyper-v") || nm.Contains("docker");
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("127.") || ip.StartsWith("169.254.")) continue;
                        if (!isVirtual && (ip.StartsWith("192.168.") || ip.StartsWith("10.") || ip.StartsWith("172.")))
                            preferred.Add(ip);
                        else
                            others.Add(ip);
                    }
                }
            }
            catch { }
            preferred.AddRange(others);
            return preferred;
        }
    }
}

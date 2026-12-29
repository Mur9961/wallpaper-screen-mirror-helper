using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ScreenMirrorHelper
{
    static class Program
    {
        // ---------- Win32 ----------
        const int SRCCOPY = 0x00CC0020;
        const int CAPTUREBLT = 0x40000000;
        const int HALFTONE = 4;

        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, int rop);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr lppt);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        // ---------- Config ----------
        static int Port = 18765;
        static int Fps = 20;
        static int OutW = 1280;
        static int OutH = 720;
        static long Quality = 82;
        static int DayStart = 6;
        static int DayEnd = 18;

        static string BaseDir;
        static string LogPath;
        static volatile bool Running = true;

        static readonly object FrameLock = new object();
        static byte[] LatestFrame = null;
        static long FrameId = 0;
        static int StreamClients = 0;
        static volatile int CaptureMs = 0;
        static double ActualFps = 0;
        static string ScreenInfo = "";
        static DateTime StartedAt = DateTime.Now;

        [STAThread]
        static void Main(string[] args)
        {
            try
            {
                BaseDir = AppDomain.CurrentDomain.BaseDirectory;
                LogPath = Path.Combine(BaseDir, "helper.log");
                LoadConfig();

                bool createdNew;
                using (var mutex = new Mutex(true, "Local\\ScreenMirrorHelper_" + Port, out createdNew))
                {
                    if (!createdNew)
                    {
                        return;
                    }
                    try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { SetProcessDPIAware(); }
                    Rectangle b = Screen.PrimaryScreen.Bounds;
                    ScreenInfo = string.Format("primary {0}x{1} at {2},{3}", b.Width, b.Height, b.Left, b.Top);
                    Log("START port=" + Port + " fps=" + Fps + " out=" + OutW + "x" + OutH + " q=" + Quality + " | " + ScreenInfo);

                    var cap = new Thread(CaptureLoop);
                    cap.IsBackground = true;
                    cap.Priority = ThreadPriority.AboveNormal;
                    cap.Start();

                    var listener = new TcpListener(IPAddress.Loopback, Port);
                    listener.Start();
                    Log("LISTEN 127.0.0.1:" + Port);

                    while (Running)
                    {
                        TcpClient client = listener.AcceptTcpClient();
                        ThreadPool.QueueUserWorkItem(HandleClient, client);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("FATAL " + ex);
            }
        }

        static void LoadConfig()
        {
            try
            {
                string p = Path.Combine(BaseDir, "config.ini");
                if (!File.Exists(p)) return;
                foreach (string raw in File.ReadAllLines(p))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "port": int.TryParse(v, out Port); break;
                        case "fps": int.TryParse(v, out Fps); break;
                        case "width": int.TryParse(v, out OutW); break;
                        case "height": int.TryParse(v, out OutH); break;
                        case "quality": long.TryParse(v, out Quality); break;
                        case "daystart": int.TryParse(v, out DayStart); break;
                        case "dayend": int.TryParse(v, out DayEnd); break;
                    }
                }
                if (Port < 1 || Port > 65535) Port = 18765;
                if (Fps < 1 || Fps > 60) Fps = 20;
                if (OutW < 160 || OutW > 3840) OutW = 1280;
                if (OutH < 90 || OutH > 2160) OutH = 720;
                if (Quality < 30 || Quality > 100) Quality = 82;
                if (DayStart < 0 || DayStart > 23) DayStart = 6;
                if (DayEnd < 0 || DayEnd > 23) DayEnd = 18;
            }
            catch (Exception ex) { Log("CONFIGERR " + ex.Message); }
        }

        static void SaveConfig()
        {
            try
            {
                string p = Path.Combine(BaseDir, "config.ini");
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# 主屏镜像助手配置（保存后自动生效）");
                sb.AppendLine("port=" + Port);
                sb.AppendLine("fps=" + Fps);
                sb.AppendLine("width=" + OutW);
                sb.AppendLine("height=" + OutH);
                sb.AppendLine("quality=" + Quality);
                sb.AppendLine("dayStart=" + DayStart);
                sb.AppendLine("dayEnd=" + DayEnd);
                File.WriteAllText(p, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex) { Log("SAVECONFIGERR " + ex.Message); }
        }

        static void Log(string msg)
        {
            try
            {
                lock (typeof(Program))
                {
                    File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        // ---------- Screen capture loop ----------
        static void CaptureLoop()
        {
            Rectangle bounds = Screen.PrimaryScreen.Bounds;
            // Keep output aspect matching primary monitor.
            int outW = OutW;
            int outH = OutH;
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                double aspect = (double)bounds.Width / bounds.Height;
                int fitH = (int)Math.Round(outW / aspect);
                if (Math.Abs(fitH - outH) > 2)
                {
                    outH = fitH;
                }
            }
            if (outW < 2) outW = 2;
            if (outH < 2) outH = 2;

            ImageCodecInfo jpegCodec = GetJpegCodec();
            EncoderParameters encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Quality);

            using (Bitmap bmp = new Bitmap(outW, outH, PixelFormat.Format24bppRgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                int frameInterval = Math.Max(1, 1000 / Fps);
                long ticksWindow = Stopwatch.GetTimestamp();
                int framesInWindow = 0;
                Stopwatch sw = new Stopwatch();

                while (Running)
                {
                    sw.Restart();
                    try
                    {
                        IntPtr dst = g.GetHdc();
                        IntPtr src = GetDC(IntPtr.Zero);
                        try
                        {
                            SetStretchBltMode(dst, HALFTONE);
                            SetBrushOrgEx(dst, 0, 0, IntPtr.Zero);
                            bool ok = StretchBlt(dst, 0, 0, outW, outH, src, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SRCCOPY);
                        }
                        finally
                        {
                            g.ReleaseHdc(dst);
                            if (src != IntPtr.Zero) ReleaseDC(IntPtr.Zero, src);
                        }

                        byte[] jpeg;
                        using (MemoryStream ms = new MemoryStream(65536))
                        {
                            bmp.Save(ms, jpegCodec, encParams);
                            jpeg = ms.ToArray();
                        }

                        lock (FrameLock)
                        {
                            LatestFrame = jpeg;
                            FrameId++;
                        }

                        framesInWindow++;
                        long elapsedTicks = Stopwatch.GetTimestamp() - ticksWindow;
                        double secs = (double)elapsedTicks / Stopwatch.Frequency;
                        if (secs >= 1.0)
                        {
                            ActualFps = framesInWindow / secs;
                            framesInWindow = 0;
                            ticksWindow = Stopwatch.GetTimestamp();
                        }
                    }
                    catch (Exception ex)
                    {
                        Log("CAPTUREERR " + ex.Message);
                        Thread.Sleep(200);
                    }
                    CaptureMs = (int)sw.ElapsedMilliseconds;
                    int sleep = frameInterval - (int)sw.ElapsedMilliseconds;
                    if (sleep > 0) Thread.Sleep(sleep);
                }
            }
        }

        static ImageCodecInfo GetJpegCodec()
        {
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
            {
                if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
            }
            return null;
        }

        // ---------- HTTP server ----------
        static void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            try
            {
                client.NoDelay = true;
                NetworkStream ns = client.GetStream();
                ns.ReadTimeout = 5000;
                byte[] buf = new byte[4096];
                int n = ns.Read(buf, 0, buf.Length);
                if (n <= 0) { client.Close(); return; }
                string req = Encoding.ASCII.GetString(buf, 0, n);
                int lineEnd = req.IndexOf("\r\n");
                string firstLine = lineEnd > 0 ? req.Substring(0, lineEnd) : req;
                string[] parts = firstLine.Split(' ');
                if (parts.Length < 2) { client.Close(); return; }
                string method = parts[0].ToUpperInvariant();
                string url = parts[1];
                string path = url;
                string query = "";
                int q = url.IndexOf('?');
                if (q >= 0) { path = url.Substring(0, q); query = url.Substring(q + 1); }

                if (path == "/stream.mjpg" || path == "/stream")
                {
                    if (method == "HEAD") { SendText(ns, "200 OK", "multipart/x-mixed-replace; boundary=frame", new byte[0]); client.Close(); return; }
                    StreamMjpeg(client, ns);
                    return;
                }
                if (path == "/frame.jpg" || path == "/frame")
                {
                    byte[] data;
                    lock (FrameLock) { data = LatestFrame; }
                    if (data == null) { SendText(ns, "503 Service Unavailable", "text/plain", Encoding.ASCII.GetBytes("no frame yet")); }
                    else SendBinary(ns, "200 OK", "image/jpeg", data);
                    client.Close();
                    return;
                }
                if (path == "/status")
                {
                    byte[] data;
                    lock (FrameLock) { data = LatestFrame; }
                    string json = string.Format(
                        "{{\"ok\":true,\"frame\":{0},\"bytes\":{1},\"clients\":{2},\"captureMs\":{3},\"fps\":{4},\"actualFps\":{5},\"width\":{6},\"height\":{7},\"port\":{8},\"screen\":\"{9}\",\"uptime\":{10}}}",
                        FrameId, data == null ? 0 : data.Length, Volatile.Read(ref StreamClients), CaptureMs, Fps,
                        Math.Round(ActualFps, 1), OutW, OutH, Port, ScreenInfo,
                        (int)(DateTime.Now - StartedAt).TotalSeconds);
                    SendText(ns, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                    client.Close();
                    return;
                }
                if (path == "/config")
                {
                    string json = string.Format("{{\"ok\":true,\"dayStart\":{0},\"dayEnd\":{1},\"port\":{2},\"fps\":{3},\"width\":{4},\"height\":{5}}}",
                        DayStart, DayEnd, Port, Fps, OutW, OutH);
                    SendText(ns, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                    client.Close();
                    return;
                }
                if (path == "/settime")
                {
                    string ds = GetQueryParam(query, "dayStart");
                    string de = GetQueryParam(query, "dayEnd");
                    int v;
                    if (int.TryParse(ds, out v) && v >= 0 && v <= 23) DayStart = v;
                    if (int.TryParse(de, out v) && v >= 0 && v <= 23) DayEnd = v;
                    SaveConfig();
                    string json = string.Format("{{\"ok\":true,\"dayStart\":{0},\"dayEnd\":{1}}}", DayStart, DayEnd);
                    Log("SETTIME dayStart=" + DayStart + " dayEnd=" + DayEnd);
                    SendText(ns, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                    client.Close();
                    return;
                }
                if (path == "/log")
                {
                    string msg = GetQueryParam(query, "m");
                    if (msg.Length > 4000) msg = msg.Substring(0, 4000);
                    Log("CLIENT " + msg);
                    SendText(ns, "200 OK", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("OK"));
                    client.Close();
                    return;
                }
                if (path == "/quit" || path == "/stop")
                {
                    SendText(ns, "200 OK", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("bye"));
                    client.Close();
                    Running = false;
                    Log("STOP requested");
                    ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(150); Environment.Exit(0); });
                    return;
                }
                SendText(ns, "200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(
                    "<html><body style='font-family:monospace;background:#111;color:#ddd'><h3>ScreenMirrorHelper</h3>" +
                    "<p><a style='color:#8cf' href='/status'>/status</a> | /frame.jpg | /stream.mjpg</p></body></html>"));
                client.Close();
            }
            catch
            {
                try { client.Close(); } catch { }
            }
        }

        static string GetQueryParam(string query, string name)
        {
            foreach (string kv in query.Split('&'))
            {
                int eq = kv.IndexOf('=');
                string k = eq >= 0 ? kv.Substring(0, eq) : kv;
                if (k == name)
                {
                    string v = eq >= 0 ? kv.Substring(eq + 1) : "";
                    try { return Uri.UnescapeDataString(v.Replace('+', ' ')); } catch { return v; }
                }
            }
            return "";
        }

        static void SendText(NetworkStream ns, string status, string contentType, byte[] body)
        {
            string h = "HTTP/1.1 " + status + "\r\nContent-Type: " + contentType +
                       "\r\nContent-Length: " + body.Length +
                       "\r\nCache-Control: no-cache, no-store, must-revalidate\r\nPragma: no-cache\r\n" +
                       "Access-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(h);
            ns.Write(hb, 0, hb.Length);
            if (body.Length > 0) ns.Write(body, 0, body.Length);
            ns.Flush();
        }

        static void SendBinary(NetworkStream ns, string status, string contentType, byte[] body)
        {
            SendText(ns, status, contentType, body);
        }

        static void StreamMjpeg(TcpClient client, NetworkStream ns)
        {
            Interlocked.Increment(ref StreamClients);
            try
            {
                ns.WriteTimeout = 4000;
                string header = "HTTP/1.1 200 OK\r\n" +
                                "Content-Type: multipart/x-mixed-replace; boundary=frame\r\n" +
                                "Cache-Control: no-cache, no-store, must-revalidate\r\n" +
                                "Pragma: no-cache\r\n" +
                                "Access-Control-Allow-Origin: *\r\n" +
                                "Connection: close\r\n\r\n";
                byte[] hb = Encoding.ASCII.GetBytes(header);
                ns.Write(hb, 0, hb.Length);
                long lastId = -1;
                while (Running)
                {
                    byte[] data; long id;
                    lock (FrameLock) { data = LatestFrame; id = FrameId; }
                    if (data == null || id == lastId)
                    {
                        Thread.Sleep(10);
                        continue;
                    }
                    lastId = id;
                    string part = "--frame\r\nContent-Type: image/jpeg\r\nContent-Length: " + data.Length + "\r\nX-Frame-Id: " + id + "\r\n\r\n";
                    byte[] pb = Encoding.ASCII.GetBytes(part);
                    ns.Write(pb, 0, pb.Length);
                    ns.Write(data, 0, data.Length);
                    ns.Write(new byte[] { 13, 10 }, 0, 2);
                    ns.Flush();
                    Thread.Sleep(5);
                }
            }
            catch { }
            finally
            {
                Interlocked.Decrement(ref StreamClients);
                try { client.Close(); } catch { }
            }
        }
    }
}
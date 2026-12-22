using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

static class OmvJson {
    public static string Escape(string s) {
        if (s == null) return "";
        StringBuilder sb = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++) {
            char c = s[i];
            if (c == '"') sb.Append("\\\"");
            else if (c == '\\') sb.Append("\\\\");
            else if (c == '\b') sb.Append("\\b");
            else if (c == '\f') sb.Append("\\f");
            else if (c == '\n') sb.Append("\\n");
            else if (c == '\r') sb.Append("\\r");
            else if (c == '\t') sb.Append("\\t");
            else if (c < 0x20) sb.Append("\\u" + ((int)c).ToString("x4"));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    public static string Quote(string s) {
        return "\"" + Escape(s) + "\"";
    }

    public static string Stringify(object obj) {
        if (obj == null) return "null";
        if (obj is bool) return ((bool)obj) ? "true" : "false";
        if (obj is string) return Quote((string)obj);
        if (obj is int || obj is long || obj is uint || obj is ulong || obj is short || obj is byte)
            return Convert.ToString(obj, CultureInfo.InvariantCulture);
        if (obj is double || obj is float || obj is decimal)
            return Convert.ToString(obj, CultureInfo.InvariantCulture);
        Dictionary<string, object> dict = obj as Dictionary<string, object>;
        if (dict != null) {
            StringBuilder sb = new StringBuilder();
            sb.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, object> kv in dict) {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(Quote(kv.Key)); sb.Append(':'); sb.Append(Stringify(kv.Value));
            }
            sb.Append('}');
            return sb.ToString();
        }
        List<object> list = obj as List<object>;
        if (list != null) {
            StringBuilder sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < list.Count; i++) {
                if (i > 0) sb.Append(',');
                sb.Append(Stringify(list[i]));
            }
            sb.Append(']');
            return sb.ToString();
        }
        return Quote(obj.ToString());
    }

    public static object Parse(string json) {
        Parser p = new Parser(json ?? "");
        object v = p.ParseValue(0);
        p.SkipWs();
        if (p.Pos != p.Src.Length) throw new FormatException("Unexpected trailing data at pos " + p.Pos);
        return v;
    }

    public static bool TryValidate(string json, out object parsed, out string error) {
        try { parsed = Parse(json); error = ""; return true; }
        catch (Exception ex) { parsed = null; error = ex.Message; return false; }
    }

    public static object GetPath(object root, string path) {
        if (root == null || string.IsNullOrEmpty(path)) return root;
        object cur = root;
        string[] parts = path.Split('.');
        for (int i = 0; i < parts.Length; i++) {
            if (cur == null) return null;
            string seg = parts[i];
            int lb = seg.IndexOf('[');
            if (lb >= 0) {
                string name = seg.Substring(0, lb);
                if (name.Length > 0) {
                    Dictionary<string, object> d = cur as Dictionary<string, object>;
                    if (d == null || !d.ContainsKey(name)) return null;
                    cur = d[name];
                }
                int pos = lb;
                while (pos < seg.Length && seg[pos] == '[') {
                    int rb = seg.IndexOf(']', pos + 1);
                    if (rb < 0) return null;
                    int idx;
                    if (!int.TryParse(seg.Substring(pos + 1, rb - pos - 1), out idx)) return null;
                    List<object> lst = cur as List<object>;
                    if (lst == null || idx < 0 || idx >= lst.Count) return null;
                    cur = lst[idx];
                    pos = rb + 1;
                }
            } else {
                Dictionary<string, object> d = cur as Dictionary<string, object>;
                if (d == null || !d.ContainsKey(seg)) return null;
                cur = d[seg];
            }
        }
        return cur;
    }

    class Parser {
        public string Src; public int Pos;
        public Parser(string s) { Src = s; Pos = 0; }
        public void SkipWs() {
            while (Pos < Src.Length) {
                char c = Src[Pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') Pos++;
                else break;
            }
        }
        public object ParseValue(int depth) {
            if (depth > 64) throw new FormatException("JSON nesting too deep");
            SkipWs();
            if (Pos >= Src.Length) throw new FormatException("Unexpected end of JSON");
            char c = Src[Pos];
            if (c == '{') return ParseObject(depth + 1);
            if (c == '[') return ParseArray(depth + 1);
            if (c == '"') return ParseString();
            if (c == 't') { Expect("true"); return true; }
            if (c == 'f') { Expect("false"); return false; }
            if (c == 'n') { Expect("null"); return null; }
            if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
            throw new FormatException("Invalid token '" + c + "' at pos " + Pos);
        }
        void Expect(string lit) {
            if (Pos + lit.Length > Src.Length || string.CompareOrdinal(Src, Pos, lit, 0, lit.Length) != 0)
                throw new FormatException("Expected '" + lit + "' at pos " + Pos);
            Pos += lit.Length;
        }
        Dictionary<string, object> ParseObject(int depth) {
            Dictionary<string, object> d = new Dictionary<string, object>();
            Pos++; SkipWs();
            if (Pos < Src.Length && Src[Pos] == '}') { Pos++; return d; }
            while (true) {
                SkipWs();
                if (Pos >= Src.Length || Src[Pos] != '"') throw new FormatException("Expected string key at pos " + Pos);
                string k = ParseString();
                SkipWs();
                if (Pos >= Src.Length || Src[Pos] != ':') throw new FormatException("Expected ':' at pos " + Pos);
                Pos++;
                d[k] = ParseValue(depth);
                SkipWs();
                if (Pos >= Src.Length) throw new FormatException("Unclosed object");
                if (Src[Pos] == '}') { Pos++; return d; }
                if (Src[Pos] != ',') throw new FormatException("Expected ',' or '}' at pos " + Pos);
                Pos++;
            }
        }
        List<object> ParseArray(int depth) {
            List<object> list = new List<object>();
            Pos++; SkipWs();
            if (Pos < Src.Length && Src[Pos] == ']') { Pos++; return list; }
            while (true) {
                list.Add(ParseValue(depth));
                SkipWs();
                if (Pos >= Src.Length) throw new FormatException("Unclosed array");
                if (Src[Pos] == ']') { Pos++; return list; }
                if (Src[Pos] != ',') throw new FormatException("Expected ',' or ']' at pos " + Pos);
                Pos++;
            }
        }
        string ParseString() {
            Pos++;
            StringBuilder sb = new StringBuilder();
            while (Pos < Src.Length) {
                char c = Src[Pos++];
                if (c == '"') return sb.ToString();
                if (c < 0x20) throw new FormatException("Unescaped control char in string");
                if (c == '\\') {
                    if (Pos >= Src.Length) throw new FormatException("Unterminated escape");
                    char e = Src[Pos++];
                    if (e == '"' || e == '\\' || e == '/') sb.Append(e);
                    else if (e == 'b') sb.Append('\b');
                    else if (e == 'f') sb.Append('\f');
                    else if (e == 'n') sb.Append('\n');
                    else if (e == 'r') sb.Append('\r');
                    else if (e == 't') sb.Append('\t');
                    else if (e == 'u') {
                        if (Pos + 4 > Src.Length) throw new FormatException("Invalid \\u escape");
                        sb.Append((char)Convert.ToInt32(Src.Substring(Pos, 4), 16));
                        Pos += 4;
                    } else throw new FormatException("Invalid escape '\\" + e + "'");
                } else sb.Append(c);
            }
            throw new FormatException("Unterminated string");
        }
        object ParseNumber() {
            int st = Pos;
            if (Src[Pos] == '-') Pos++;
            if (Pos >= Src.Length) throw new FormatException("Invalid number");
            if (Src[Pos] == '0') Pos++;
            else if (Src[Pos] >= '1' && Src[Pos] <= '9') { while (Pos < Src.Length && Src[Pos] >= '0' && Src[Pos] <= '9') Pos++; }
            else throw new FormatException("Invalid number at pos " + Pos);
            bool isFloat = false;
            if (Pos < Src.Length && Src[Pos] == '.') {
                isFloat = true; Pos++;
                if (Pos >= Src.Length || Src[Pos] < '0' || Src[Pos] > '9') throw new FormatException("Invalid fraction");
                while (Pos < Src.Length && Src[Pos] >= '0' && Src[Pos] <= '9') Pos++;
            }
            if (Pos < Src.Length && (Src[Pos] == 'e' || Src[Pos] == 'E')) {
                isFloat = true; Pos++;
                if (Pos < Src.Length && (Src[Pos] == '+' || Src[Pos] == '-')) Pos++;
                if (Pos >= Src.Length || Src[Pos] < '0' || Src[Pos] > '9') throw new FormatException("Invalid exponent");
                while (Pos < Src.Length && Src[Pos] >= '0' && Src[Pos] <= '9') Pos++;
            }
            string num = Src.Substring(st, Pos - st);
            if (!isFloat) { long lv; if (long.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv)) return lv; }
            return double.Parse(num, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}

class OmvHttpResponse {
    public int Status;
    public string Body = "";
    public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

static class OmvHttpClient {
    static OmvHttpClient() {
        try {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768 | SecurityProtocolType.Tls;
        } catch { }
    }

    public static OmvHttpResponse RequestWithRetry(string method, string url, string body, Dictionary<string, string> headers, int timeoutMs, int retries) {
        int attempts = Math.Max(1, retries + 1);
        Exception lastEx = null;
        for (int i = 0; i < attempts; i++) {
            try {
                OmvHttpResponse r = Request(method, url, body, headers, timeoutMs);
                if (i + 1 < attempts && (r.Status == 502 || r.Status == 503 || r.Status == 504)) { Thread.Sleep(250 * (i + 1)); continue; }
                return r;
            } catch (Exception ex) {
                lastEx = ex;
                if (i + 1 < attempts) Thread.Sleep(250 * (i + 1));
            }
        }
        throw lastEx;
    }

    public static OmvHttpResponse Request(string method, string url, string body, Dictionary<string, string> headers, int timeoutMs) {
        OmvHttpResponse res = new OmvHttpResponse();
        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
        req.Method = method.ToUpperInvariant();
        req.Timeout = timeoutMs > 0 ? timeoutMs : 15000;
        req.ReadWriteTimeout = req.Timeout;
        req.UserAgent = "ompivec/2.2.1";
        req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
        string contentType = "application/json; charset=utf-8";
        if (headers != null) {
            foreach (KeyValuePair<string, string> kv in headers) {
                string k = kv.Key.Trim();
                if (string.Equals(k, "Content-Type", StringComparison.OrdinalIgnoreCase)) contentType = kv.Value;
                else if (string.Equals(k, "User-Agent", StringComparison.OrdinalIgnoreCase)) req.UserAgent = kv.Value;
                else if (string.Equals(k, "Accept", StringComparison.OrdinalIgnoreCase)) req.Accept = kv.Value;
                else if (string.Equals(k, "Referer", StringComparison.OrdinalIgnoreCase)) req.Referer = kv.Value;
                else if (string.Equals(k, "Content-Length", StringComparison.OrdinalIgnoreCase) || string.Equals(k, "Host", StringComparison.OrdinalIgnoreCase)) continue;
                else req.Headers[k] = kv.Value;
            }
        }
        if (!string.IsNullOrEmpty(body) && req.Method != "GET" && req.Method != "HEAD") {
            byte[] data = Encoding.UTF8.GetBytes(body);
            req.ContentType = contentType;
            req.ContentLength = data.Length;
            using (Stream st = req.GetRequestStream()) st.Write(data, 0, data.Length);
        }
        HttpWebResponse resp = null;
        try { resp = (HttpWebResponse)req.GetResponse(); }
        catch (WebException wex) {
            resp = wex.Response as HttpWebResponse;
            if (resp == null) throw;
        }
        using (resp) {
            res.Status = (int)resp.StatusCode;
            for (int i = 0; i < resp.Headers.Count; i++) res.Headers[resp.Headers.GetKey(i)] = resp.Headers.Get(i);
            Stream rs = resp.GetResponseStream();
            if (rs != null) using (StreamReader sr = new StreamReader(rs, Encoding.UTF8)) res.Body = sr.ReadToEnd();
        }
        return res;
    }
}

static class OmvWsClient {
    const string WS_GUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    public static string ComputeAccept(string key) {
        using (SHA1 sha = SHA1.Create()) {
            return Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key.Trim() + WS_GUID)));
        }
    }

    public static int ReadExact(Stream s, byte[] buf, int off, int count) {
        int total = 0;
        while (total < count) {
            int n = s.Read(buf, off + total, count - total);
            if (n <= 0) return -1;
            total += n;
        }
        return total;
    }

    public static void SendFrame(Stream s, byte opcode, byte[] payload, bool mask) {
        int len = (payload != null) ? payload.Length : 0;
        List<byte> hdr = new List<byte>(14);
        hdr.Add((byte)(0x80 | (opcode & 0x0F)));
        byte mBit = mask ? (byte)0x80 : (byte)0;
        if (len < 126) hdr.Add((byte)(mBit | len));
        else if (len <= 65535) { hdr.Add((byte)(mBit | 126)); hdr.Add((byte)(len >> 8)); hdr.Add((byte)(len & 0xFF)); }
        else {
            hdr.Add((byte)(mBit | 127));
            long l64 = len;
            for (int i = 7; i >= 0; i--) hdr.Add((byte)((l64 >> (i * 8)) & 0xFF));
        }
        byte[] outBuf;
        if (mask) {
            byte[] mkey = new byte[4];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(mkey);
            hdr.AddRange(mkey);
            outBuf = new byte[hdr.Count + len];
            hdr.CopyTo(outBuf, 0);
            for (int i = 0; i < len; i++) outBuf[hdr.Count + i] = (byte)(payload[i] ^ mkey[i & 3]);
        } else {
            outBuf = new byte[hdr.Count + len];
            hdr.CopyTo(outBuf, 0);
            if (len > 0) Array.Copy(payload, 0, outBuf, hdr.Count, len);
        }
        s.Write(outBuf, 0, outBuf.Length);
        s.Flush();
    }

    public static string ReadHttpHeader(Stream s) {
        MemoryStream ms = new MemoryStream();
        int matched = 0;
        while (ms.Length < 16384) {
            int b = s.ReadByte();
            if (b < 0) break;
            ms.WriteByte((byte)b);
            if ((matched == 0 || matched == 2) && b == '\r') matched++;
            else if ((matched == 1 || matched == 3) && b == '\n') matched++;
            else matched = (b == '\r') ? 1 : 0;
            if (matched == 4) break;
        }
        return Encoding.ASCII.GetString(ms.ToArray());
    }

    public static string PingUrl(string url, string message) {
        Uri uri = new Uri(url);
        bool tls = string.Equals(uri.Scheme, "wss", StringComparison.OrdinalIgnoreCase);
        int port = uri.Port > 0 ? uri.Port : (tls ? 443 : 80);
        using (TcpClient cli = new TcpClient()) {
            cli.ReceiveTimeout = 10000; cli.SendTimeout = 10000;
            cli.Connect(uri.Host, port);
            Stream st = cli.GetStream();
            if (tls) { SslStream ssl = new SslStream(st, false); ssl.AuthenticateAsClient(uri.Host); st = ssl; }
            byte[] keyBytes = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(keyBytes);
            string key = Convert.ToBase64String(keyBytes);
            string req = "GET " + uri.PathAndQuery + " HTTP/1.1\r\n" +
                         "Host: " + uri.Authority + "\r\n" +
                         "Upgrade: websocket\r\nConnection: Upgrade\r\n" +
                         "Sec-WebSocket-Key: " + key + "\r\nSec-WebSocket-Version: 13\r\n\r\n";
            byte[] rb = Encoding.ASCII.GetBytes(req);
            st.Write(rb, 0, rb.Length); st.Flush();
            string respHdr = ReadHttpHeader(st);
            if (!respHdr.StartsWith("HTTP/1.1 101") && !respHdr.StartsWith("HTTP/1.0 101"))
                throw new Exception("Handshake failed: " + respHdr.Split('\n')[0].Trim());
            if (respHdr.IndexOf(ComputeAccept(key), StringComparison.Ordinal) < 0)
                throw new Exception("Invalid Sec-WebSocket-Accept");
            SendFrame(st, 0x1, Encoding.UTF8.GetBytes(message), true);
            while (true) {
            byte[] h2 = new byte[2];
            if (ReadExact(st, h2, 0, 2) < 0) throw new Exception("Connection closed");
            int op = h2[0] & 0x0F;
            bool masked = (h2[1] & 0x80) != 0;
            long plen = h2[1] & 0x7F;
            if (plen == 126) { byte[] b2 = new byte[2]; if (ReadExact(st, b2, 0, 2) < 0) throw new Exception("Truncated len"); plen = (b2[0] << 8) | b2[1]; }
            else if (plen == 127) { byte[] b8 = new byte[8]; if (ReadExact(st, b8, 0, 8) < 0) throw new Exception("Truncated len"); plen = 0; for (int i = 0; i < 8; i++) plen = (plen << 8) | b8[i]; }
            if (plen < 0 || plen > 1048576L) throw new Exception("Frame too large");
            byte[] mk = new byte[4]; if (masked && ReadExact(st, mk, 0, 4) < 0) throw new Exception("Truncated mask");
            byte[] data = new byte[(int)plen];
            if (data.Length > 0 && ReadExact(st, data, 0, data.Length) < 0) throw new Exception("Truncated payload");
            if (masked) for (int i = 0; i < data.Length; i++) data[i] ^= mk[i & 3];
            if (op == 0x9) { SendFrame(st, 0xA, data, true); continue; } if (op == 0x8) return "[closed]";
            SendFrame(st, 0x8, new byte[0], true);
            return "[op=" + op + "] " + Encoding.UTF8.GetString(data);
            }
        }
    }
}
class WsClientSession {
    public Stream Stream; public TcpClient Tcp; public string Room = "default";
    public object WriteLock = new object(); public long Id;
}

class OmvServer {
    public string Host = "0.0.0.0", PublicDir = ".", FilesDir = ".", ApiKey = "", CorsOrigin = "*";
    public int Port = 8080, RateLimitPerMin = 120, MaxWsFrame = 1048576;
    public bool AllowProxy = false;
    public HashSet<string> ProxyAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    volatile bool running = true;
    TcpListener listener;
    long startedUtcSec, reqCount, wsMsgCount, nextWsId;
    int activeConns; [ThreadStatic] static bool curIsHead;
    object hubLock = new object(), rateLock = new object();
    List<WsClientSession> wsClients = new List<WsClientSession>();
    Dictionary<string, List<long>> rateMap = new Dictionary<string, List<long>>();

    static long NowSec() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds; }
    static string SanitizeRoom(string r) {
        if (string.IsNullOrEmpty(r)) return "default";
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < r.Length && sb.Length < 64; i++) {
            char c = r[i];
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.') sb.Append(c);
        }
        return sb.Length > 0 ? sb.ToString() : "default";
    }

    public void Run() {
        PublicDir = Path.GetFullPath(PublicDir);
        FilesDir = Path.GetFullPath(FilesDir);
        startedUtcSec = NowSec();
        IPAddress ip = (Host == "0.0.0.0" || Host == "*") ? IPAddress.Any : IPAddress.Parse(Host);
        listener = new TcpListener(ip, Port);
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start(64);
        Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e) { e.Cancel = true; running = false; try { listener.Stop(); } catch { } };
        Console.WriteLine("{\"event\":\"server_start\",\"engine\":\"ompivec-cs\",\"host\":" + OmvJson.Quote(Host) + ",\"port\":" + Port + ",\"files_dir\":" + OmvJson.Quote(FilesDir) + ",\"proxy\":" + (AllowProxy ? "true" : "false") + "}");
        while (running) {
            try {
                TcpClient cli = listener.AcceptTcpClient();
                if (Interlocked.Increment(ref activeConns) > 128) { Interlocked.Decrement(ref activeConns); cli.Close(); continue; }
                cli.NoDelay = true; cli.ReceiveTimeout = 30000; cli.SendTimeout = 30000;
                Thread t = new Thread(HandleClient); t.IsBackground = true; t.Start(cli);
            } catch { if (!running) break; }
        }
        lock (hubLock) { for (int i = 0; i < wsClients.Count; i++) try { wsClients[i].Tcp.Close(); } catch { } }
        Console.WriteLine("{\"event\":\"server_stop\"}");
    }

    bool CheckRate(string ip) {
        if (RateLimitPerMin <= 0) return true;
        long now = NowSec(), cutoff = now - 60;
        lock (rateLock) {
            List<long> hits;
            if (!rateMap.TryGetValue(ip, out hits)) {
                if (rateMap.Count > 4096) rateMap.Clear();
                hits = new List<long>(); rateMap[ip] = hits;
            }
            hits.RemoveAll(delegate(long ts) { return ts < cutoff; });
            if (hits.Count >= RateLimitPerMin) return false;
            hits.Add(now); return true;
        }
    }

    bool CheckAuth(Dictionary<string, string> hdrs, Dictionary<string, string> query) {
        if (string.IsNullOrEmpty(ApiKey)) return true;
        string v;
        if (hdrs.TryGetValue("Authorization", out v) && v.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && string.Equals(v.Substring(7).Trim(), ApiKey, StringComparison.Ordinal)) return true;
        if (hdrs.TryGetValue("X-API-Key", out v) && string.Equals(v.Trim(), ApiKey, StringComparison.Ordinal)) return true;
        if (query.TryGetValue("key", out v) && string.Equals(v, ApiKey, StringComparison.Ordinal)) return true;
        return false;
    }

    static Dictionary<string, string> ParseQuery(string qs) {
        Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(qs)) return d;
        foreach (string pair in qs.Split('&')) {
            if (pair.Length == 0) continue;
            int eq = pair.IndexOf('=');
            if (eq > 0) d[Uri.UnescapeDataString(pair.Substring(0, eq).Replace('+', ' '))] = Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
            else d[Uri.UnescapeDataString(pair.Replace('+', ' '))] = "";
        }
        return d;
    }

    string SafeResolve(string root, string rel) {
        if (string.IsNullOrEmpty(rel) || rel.IndexOf('\0') >= 0) return null;
        string clean = rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(Path.Combine(root, clean));
        string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString()) ? root : (root + Path.DirectorySeparatorChar);
        StringComparison cmp = (Path.DirectorySeparatorChar == '\\') ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.StartsWith(prefix, cmp) ? full : null;
    }

    static string MimeType(string p) {
        string e = Path.GetExtension(p).ToLowerInvariant();
        if (e == ".html" || e == ".htm") return "text/html; charset=utf-8";
        if (e == ".css") return "text/css; charset=utf-8";
        if (e == ".js") return "application/javascript; charset=utf-8";
        if (e == ".json") return "application/json; charset=utf-8";
        if (e == ".txt" || e == ".md" || e == ".omv" || e == ".oma" || e == ".glsl" || e == ".cfg" || e == ".c" || e == ".h" || e == ".cs" || e == ".py") return "text/plain; charset=utf-8";
        if (e == ".png") return "image/png"; if (e == ".jpg" || e == ".jpeg") return "image/jpeg";
        if (e == ".svg") return "image/svg+xml"; if (e == ".ico") return "image/x-icon";
        if (e == ".wav") return "audio/wav"; if (e == ".mp3") return "audio/mpeg";
        return "application/octet-stream";
    }

    void SendHttp(Stream s, int code, string reason, string ct, byte[] body, string extra) {
        if (body == null) body = new byte[0];
        StringBuilder sb = new StringBuilder();
        sb.Append("HTTP/1.1 " + code + " " + reason + "\r\nContent-Type: " + ct + "\r\nContent-Length: " + body.Length + "\r\n");
        sb.Append("Access-Control-Allow-Origin: " + CorsOrigin + "\r\nAccess-Control-Allow-Methods: GET, POST, PUT, DELETE, OPTIONS\r\n");
        sb.Append("Access-Control-Allow-Headers: Content-Type, Authorization, X-API-Key\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n");
        if (!string.IsNullOrEmpty(extra)) sb.Append(extra);
        sb.Append("\r\n");
        byte[] h = Encoding.ASCII.GetBytes(sb.ToString());
        s.Write(h, 0, h.Length); if (!curIsHead && body.Length > 0) s.Write(body, 0, body.Length); s.Flush();
    }
    void SendJson(Stream s, int code, string reason, string json) { SendHttp(s, code, reason, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), null); }
    void SendFileSmart(Stream s, string full, string ct, Dictionary<string, string> hdrs, string extra) {
        FileInfo fi = new FileInfo(full);
        string etag = "\"" + fi.Length.ToString("x") + "-" + fi.LastWriteTimeUtc.Ticks.ToString("x") + "\"";
        string inm;
        if (hdrs.TryGetValue("If-None-Match", out inm) && (inm.Trim() == etag || inm.Trim() == "*")) {
            SendHttp(s, 304, "Not Modified", ct, new byte[0], "ETag: " + etag + "\r\n" + (extra ?? "")); return;
        }
        long total = fi.Length; string rng;
        if (hdrs.TryGetValue("Range", out rng) && rng.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) && total > 0) {
            string spec = rng.Substring(6).Trim(); int dash = spec.IndexOf('-');
            if (dash >= 0) {
                long st = 0, en = total - 1;
                string sa = spec.Substring(0, dash).Trim(), sb = spec.Substring(dash + 1).Trim();
                bool ok = true;
                if (sa.Length == 0 && sb.Length > 0) { long suf; ok = long.TryParse(sb, out suf) && suf > 0; st = Math.Max(0, total - suf); }
                else {
                    if (sa.Length > 0) ok = long.TryParse(sa, out st);
                    if (ok && sb.Length > 0) ok = long.TryParse(sb, out en);
                }
                if (!ok || st < 0 || st >= total || en < st) {
                    SendHttp(s, 416, "Range Not Satisfiable", "text/plain", new byte[0], "Content-Range: bytes */" + total + "\r\n"); return;
                }
                if (en >= total) en = total - 1;
                int len = (int)Math.Min(en - st + 1, 4194304L);
                en = st + len - 1;
                byte[] buf = new byte[len];
                using (FileStream fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { fs.Seek(st, SeekOrigin.Begin); int rd = OmvWsClient.ReadExact(fs, buf, 0, len); if (rd < 0) return; }
                SendHttp(s, 206, "Partial Content", ct, buf, "ETag: " + etag + "\r\nAccept-Ranges: bytes\r\nContent-Range: bytes " + st + "-" + en + "/" + total + "\r\n" + (extra ?? ""));
                return;
            }
        }
        if (total > 4194304L) { SendJson(s, 413, "Payload Too Large", "{\"error\":\"use_range_header\"}"); return; }
        byte[] allB; using (FileStream fs2 = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { allB = new byte[(int)fs2.Length]; if (allB.Length > 0) OmvWsClient.ReadExact(fs2, allB, 0, allB.Length); } SendHttp(s, 200, "OK", ct, allB, "ETag: " + etag + "\r\nAccept-Ranges: bytes\r\n" + (extra ?? ""));
    }
    int BroadcastRoomCount(string room, byte opcode, byte[] payload) {
        List<WsClientSession> targets = new List<WsClientSession>();
        lock (hubLock) { for (int i = 0; i < wsClients.Count; i++) if (wsClients[i].Room == room) targets.Add(wsClients[i]); }
        int sent = 0;
        for (int i = 0; i < targets.Count; i++) {
            try { lock (targets[i].WriteLock) OmvWsClient.SendFrame(targets[i].Stream, opcode, payload, false); sent++; } catch { try { targets[i].Tcp.Close(); } catch { } }
        }
        return sent;
    }

    void HandleClient(object state) {
        TcpClient cli = (TcpClient)state; string ip = "unknown";
        try {
            IPEndPoint ep = cli.Client.RemoteEndPoint as IPEndPoint; if (ep != null) ip = ep.Address.ToString();
            NetworkStream st = cli.GetStream();
            string rawHdr = OmvWsClient.ReadHttpHeader(st); if (string.IsNullOrEmpty(rawHdr)) return; if (!rawHdr.EndsWith("\r\n\r\n")) { SendJson(st, 431, "Request Header Fields Too Large", "{\"error\":\"headers_too_large\"}"); return; }
            string[] lines = rawHdr.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            string[] rl = lines[0].Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); if (rl.Length < 2) return;
            string method = rl[0].ToUpperInvariant(), target = rl[1], path = target, qs = ""; curIsHead = (method == "HEAD");
            int qi = target.IndexOf('?'); if (qi >= 0) { path = target.Substring(0, qi); qs = target.Substring(qi + 1); }
            Dictionary<string, string> query = ParseQuery(qs);
            Dictionary<string, string> hdrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length && lines[i].Length > 0; i++) {
                int co = lines[i].IndexOf(':'); if (co > 0) hdrs[lines[i].Substring(0, co).Trim()] = lines[i].Substring(co + 1).Trim();
            }
            string xff; if (hdrs.TryGetValue("X-Forwarded-For", out xff) && xff.Length > 0) { string xi = xff.Split(',')[0].Trim(); if (xi.Length > 0) ip = xi; }
            Interlocked.Increment(ref reqCount);
            if (!CheckRate(ip)) { SendHttp(st, 429, "Too Many Requests", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"rate_limit\"}"), "Retry-After: 60\r\n"); return; }
            if (method == "OPTIONS") { SendHttp(st, 204, "No Content", "text/plain", new byte[0], null); return; }
            string upg, wsKey;
            if (path == "/ws" && hdrs.TryGetValue("Upgrade", out upg) && string.Equals(upg, "websocket", StringComparison.OrdinalIgnoreCase) && hdrs.TryGetValue("Sec-WebSocket-Key", out wsKey)) {
                if (!CheckAuth(hdrs, query)) { SendJson(st, 401, "Unauthorized", "{\"error\":\"unauthorized\"}"); return; }
                string room; if (!query.TryGetValue("room", out room) || room.Length == 0) room = "default";
                HandleWs(cli, st, wsKey, SanitizeRoom(room)); return;
            }
            string te; if (!hdrs.ContainsKey("Content-Length") && hdrs.TryGetValue("Transfer-Encoding", out te) && te.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0) { SendJson(st, 411, "Length Required", "{\"error\":\"chunked_not_supported\"}"); return; }
            long cLen = 0; string clStr; if (hdrs.TryGetValue("Content-Length", out clStr)) long.TryParse(clStr, out cLen);
            if (cLen < 0 || cLen > 2097152) { SendJson(st, 413, "Payload Too Large", "{\"error\":\"body_too_large\"}"); return; }
            byte[] bodyBytes = new byte[(int)cLen];
            if (cLen > 0 && OmvWsClient.ReadExact(st, bodyBytes, 0, (int)cLen) < 0) return;
            string bodyStr = (cLen > 0) ? Encoding.UTF8.GetString(bodyBytes) : "";
            Console.WriteLine("{\"event\":\"http\",\"ip\":" + OmvJson.Quote(ip) + ",\"method\":" + OmvJson.Quote(method) + ",\"path\":" + OmvJson.Quote(path) + "}");

            if (path == "/health") { SendJson(st, 200, "OK", "{\"status\":\"ok\",\"service\":\"ompivec\",\"uptime_s\":" + (NowSec() - startedUtcSec) + "}"); return; }
            if (path == "/metrics") {
                int wc; lock (hubLock) wc = wsClients.Count;
                SendHttp(st, 200, "OK", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("ompivec_uptime_seconds " + (NowSec() - startedUtcSec) + "\nompivec_requests_total " + Interlocked.Read(ref reqCount) + "\nompivec_ws_clients " + wc + "\nompivec_ws_messages_total " + Interlocked.Read(ref wsMsgCount) + "\n"), null); return;
            }
            if (path == "/api/info") {
                int wc; lock (hubLock) wc = wsClients.Count;
                SendJson(st, 200, "OK", "{\"engine\":\"ompivec\",\"version\":\"2.2.1\",\"platform\":\"dotnet\",\"uptime_s\":" + (NowSec() - startedUtcSec) + ",\"requests\":" + Interlocked.Read(ref reqCount) + ",\"ws_clients\":" + wc + ",\"ws_messages\":" + Interlocked.Read(ref wsMsgCount) + ",\"proxy_enabled\":" + (AllowProxy ? "true" : "false") + "}"); return;
            }
            if (path == "/api/json" && method == "POST") {
                object p; string e;
                if (OmvJson.TryValidate(bodyStr, out p, out e)) SendJson(st, 200, "OK", "{\"valid\":true,\"bytes\":" + bodyBytes.Length + "}");
                else SendJson(st, 400, "Bad Request", "{\"valid\":false,\"error\":" + OmvJson.Quote(e) + "}");
                return;
            }
            if (path == "/api/files") {
                if (!CheckAuth(hdrs, query)) { SendJson(st, 401, "Unauthorized", "{\"error\":\"unauthorized\"}"); return; }
                List<object> items = new List<object>(); string[] allF = Directory.GetFiles(FilesDir); Array.Sort(allF);
                for (int fiIdx = 0; fiIdx < allF.Length && fiIdx < 2000; fiIdx++) {
                    FileInfo fi = new FileInfo(allF[fiIdx]); if (fi.Name.StartsWith(".")) continue; Dictionary<string, object> o = new Dictionary<string, object>();
                    o["name"] = fi.Name; o["size"] = fi.Length; items.Add(o);
                }
                SendJson(st, 200, "OK", "{\"files\":" + OmvJson.Stringify(items) + "}"); return;
            }
            if (path == "/api/ws/broadcast" && method == "POST") {
                if (!CheckAuth(hdrs, query)) { SendJson(st, 401, "Unauthorized", "{\"error\":\"unauthorized\"}"); return; }
                object p; string e;
                if (!OmvJson.TryValidate(bodyStr, out p, out e)) { SendJson(st, 400, "Bad Request", "{\"error\":" + OmvJson.Quote(e) + "}"); return; }
                string room = SanitizeRoom(Convert.ToString(OmvJson.GetPath(p, "room") ?? "default"));
                string ev = "{\"op\":\"event\",\"room\":" + OmvJson.Quote(room) + ",\"from\":\"api\",\"data\":" + OmvJson.Stringify(OmvJson.GetPath(p, "data")) + ",\"ts\":" + NowSec() + "}";
                int sent = BroadcastRoomCount(room, 0x1, Encoding.UTF8.GetBytes(ev));
                SendJson(st, 200, "OK", "{\"ok\":true,\"room\":" + OmvJson.Quote(room) + ",\"sent\":" + sent + "}"); return;
            }
            if (path == "/api/file") {
                if (!CheckAuth(hdrs, query)) { SendJson(st, 401, "Unauthorized", "{\"error\":\"unauthorized\"}"); return; }
                string rel; query.TryGetValue("path", out rel); string full = SafeResolve(FilesDir, rel);
                if (full == null || !File.Exists(full)) { SendJson(st, 404, "Not Found", "{\"error\":\"file_not_found\"}"); return; }
                SendFileSmart(st, full, MimeType(full), hdrs, null); return;
            }
            if (path == "/api/omc") {
                string rel; query.TryGetValue("path", out rel); string full = SafeResolve(FilesDir, rel);
                if (full == null || !File.Exists(full)) { SendJson(st, 404, "Not Found", "{\"error\":\"file_not_found\"}"); return; }
                byte[] d = new byte[44]; int hdrRd = 0;
                using (FileStream ofs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
                    while (hdrRd < 44) { int rn = ofs.Read(d, hdrRd, 44 - hdrRd); if (rn <= 0) break; hdrRd += rn; }
                }
                if (hdrRd < 44 || Encoding.ASCII.GetString(d, 0, 4) != "OMCV") { SendJson(st, 400, "Bad Request", "{\"error\":\"invalid_omcv\"}"); return; }
                SendJson(st, 200, "OK", "{\"magic\":\"OMCV\",\"version\":" + BitConverter.ToUInt32(d, 4) + ",\"encrypted\":" + (((BitConverter.ToUInt32(d, 8) & 0x10) != 0) ? "true" : "false") + ",\"orig_bytes\":" + BitConverter.ToUInt32(d, 20) + ",\"comp_bytes\":" + BitConverter.ToUInt32(d, 28) + ",\"crc32\":" + OmvJson.Quote("0x" + BitConverter.ToUInt32(d, 40).ToString("X8")) + "}"); return;
            }
            if (path == "/api/proxy" && method == "POST") {
                if (!AllowProxy) { SendJson(st, 403, "Forbidden", "{\"error\":\"proxy_disabled\"}"); return; }
                if (string.IsNullOrEmpty(ApiKey) || !CheckAuth(hdrs, query)) { SendJson(st, 401, "Unauthorized", "{\"error\":\"api_key_required\"}"); return; }
                object p; string e;
                if (!OmvJson.TryValidate(bodyStr, out p, out e)) { SendJson(st, 400, "Bad Request", "{\"error\":" + OmvJson.Quote(e) + "}"); return; }
                string tUrl = Convert.ToString(OmvJson.GetPath(p, "url") ?? ""), tMethod = Convert.ToString(OmvJson.GetPath(p, "method") ?? "GET");
                object jb = OmvJson.GetPath(p, "body"); string tBody = (jb == null) ? "" : ((jb is string) ? (string)jb : OmvJson.Stringify(jb));
                Uri u;
                if (!Uri.TryCreate(tUrl, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https") || !ProxyAllowlist.Contains(u.Host)) { SendJson(st, 403, "Forbidden", "{\"error\":\"host_not_allowlisted\"}"); return; }
                Dictionary<string, string> fh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, object> jh = OmvJson.GetPath(p, "headers") as Dictionary<string, object>;
                if (jh != null) foreach (KeyValuePair<string, object> kv in jh) fh[kv.Key] = Convert.ToString(kv.Value ?? "");
                try {
                    OmvHttpResponse pr = OmvHttpClient.RequestWithRetry(tMethod, tUrl, tBody, fh, 15000, 1);
                    SendJson(st, 200, "OK", "{\"status\":" + pr.Status + ",\"body\":" + OmvJson.Quote(pr.Body) + "}");
                } catch (Exception pex) {
                    SendJson(st, 502, "Bad Gateway", "{\"error\":\"upstream_failed\",\"detail\":" + OmvJson.Quote(pex.Message) + "}");
                }
                return;
            }
            if (path.StartsWith("/static/")) {
                string full = SafeResolve(PublicDir, Uri.UnescapeDataString(path.Substring(8)));
                if (full == null || !File.Exists(full)) { SendJson(st, 404, "Not Found", "{\"error\":\"not_found\"}"); return; }
                SendFileSmart(st, full, MimeType(full), hdrs, "Cache-Control: public, max-age=300\r\n"); return;
            }
            if (path == "/") {
                string idx = SafeResolve(PublicDir, "index.html");
                if (idx != null && File.Exists(idx)) { SendHttp(st, 200, "OK", "text/html; charset=utf-8", File.ReadAllBytes(idx), null); return; }
                SendJson(st, 200, "OK", "{\"service\":\"ompivec\",\"version\":\"2.2.1\",\"endpoints\":[\"/health\",\"/metrics\",\"/api/info\",\"/api/json\",\"/api/files\",\"/api/file?path=\",\"/api/omc?path=\",\"/api/proxy\",\"/static/\",\"/ws?room=\"]}"); return;
            }
            SendJson(st, 404, "Not Found", "{\"error\":\"route_not_found\"}");
        } catch (Exception ex) {
            Console.WriteLine("{\"event\":\"err\",\"ip\":" + OmvJson.Quote(ip) + ",\"msg\":" + OmvJson.Quote(ex.Message) + "}");
        } finally { Interlocked.Decrement(ref activeConns); try { cli.Close(); } catch { } }
    }

    void BroadcastRoom(string room, byte opcode, byte[] payload) { BroadcastRoomCount(room, opcode, payload); }

    void HandleWs(TcpClient cli, NetworkStream st, string wsKey, string room) {
        cli.ReceiveTimeout = 0;
        byte[] hb = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + OmvWsClient.ComputeAccept(wsKey) + "\r\n\r\n");
        st.Write(hb, 0, hb.Length); st.Flush();
        WsClientSession ses = new WsClientSession(); ses.Stream = st; ses.Tcp = cli; ses.Room = room; ses.Id = Interlocked.Increment(ref nextWsId);
        lock (hubLock) wsClients.Add(ses);
        MemoryStream frag = new MemoryStream(); byte fragOp = 0;
        try {
            byte[] h2 = new byte[2];
            while (running) {
                if (OmvWsClient.ReadExact(st, h2, 0, 2) < 0) break;
                bool fin = (h2[0] & 0x80) != 0, masked = (h2[1] & 0x80) != 0; byte op = (byte)(h2[0] & 0x0F); long plen = h2[1] & 0x7F;
                if (!masked) { lock (ses.WriteLock) OmvWsClient.SendFrame(st, 0x8, new byte[0], false); break; }
                if (plen == 126) { byte[] b2 = new byte[2]; if (OmvWsClient.ReadExact(st, b2, 0, 2) < 0) break; plen = (b2[0] << 8) | b2[1]; }
                else if (plen == 127) { byte[] b8 = new byte[8]; if (OmvWsClient.ReadExact(st, b8, 0, 8) < 0) break; plen = 0; for (int i = 0; i < 8; i++) plen = (plen << 8) | b8[i]; }
                if (plen < 0 || plen > MaxWsFrame) { lock (ses.WriteLock) OmvWsClient.SendFrame(st, 0x8, new byte[0], false); break; }
                byte[] mk = new byte[4]; if (OmvWsClient.ReadExact(st, mk, 0, 4) < 0) break;
                byte[] data = new byte[(int)plen]; if (plen > 0 && OmvWsClient.ReadExact(st, data, 0, (int)plen) < 0) break;
                for (int i = 0; i < data.Length; i++) data[i] ^= mk[i & 3];
                if (op == 0x8) { lock (ses.WriteLock) OmvWsClient.SendFrame(st, 0x8, new byte[0], false); break; }
                if (op == 0x9) { lock (ses.WriteLock) OmvWsClient.SendFrame(st, 0xA, data, false); continue; }
                if (op == 0xA) continue;
                if (op == 0x0) { if (frag.Length + data.Length > MaxWsFrame) break; frag.Write(data, 0, data.Length); if (!fin) continue; data = frag.ToArray(); frag.SetLength(0); op = fragOp; }
                else if (!fin) { fragOp = op; frag.SetLength(0); frag.Write(data, 0, data.Length); continue; }
                Interlocked.Increment(ref wsMsgCount);
                if (op == 0x2) { BroadcastRoom(ses.Room, 0x2, data); continue; }
                string msg = Encoding.UTF8.GetString(data); object p; string e;
                string reply = "{\"op\":\"ack\",\"room\":" + OmvJson.Quote(ses.Room) + ",\"bytes\":" + data.Length + ",\"ts\":" + NowSec() + "}";
                if (OmvJson.TryValidate(msg, out p, out e) && p is Dictionary<string, object>) {
                    string cmd = Convert.ToString(OmvJson.GetPath(p, "op") ?? "");
                    if (cmd == "ping") reply = "{\"op\":\"pong\",\"ts\":" + NowSec() + "}";
                    else if (cmd == "join") { string nr = SanitizeRoom(Convert.ToString(OmvJson.GetPath(p, "room") ?? "default")); ses.Room = nr; reply = "{\"op\":\"joined\",\"room\":" + OmvJson.Quote(ses.Room) + "}"; }
                    else if (cmd == "broadcast") {
                        string tr = SanitizeRoom(Convert.ToString(OmvJson.GetPath(p, "room") ?? ses.Room));
                        BroadcastRoom(tr, 0x1, Encoding.UTF8.GetBytes("{\"op\":\"event\",\"room\":" + OmvJson.Quote(tr) + ",\"from\":" + ses.Id + ",\"data\":" + OmvJson.Stringify(OmvJson.GetPath(p, "data")) + ",\"ts\":" + NowSec() + "}"));
                        continue;
                    } else if (cmd == "stats") { int wc; lock (hubLock) wc = wsClients.Count; reply = "{\"op\":\"stats\",\"ws_clients\":" + wc + ",\"ws_messages\":" + Interlocked.Read(ref wsMsgCount) + ",\"uptime_s\":" + (NowSec() - startedUtcSec) + "}"; }
                }
                lock (ses.WriteLock) OmvWsClient.SendFrame(st, 0x1, Encoding.UTF8.GetBytes(reply), false);
            }
        } finally { lock (hubLock) wsClients.Remove(ses); }
    }
}

static class OmvNetCli {
    public static int Dispatch(string[] args) {
        try {
            string mode = args[0];
            if (mode == "--serve") {
                OmvServer srv = new OmvServer(); int v;
                string s = Environment.GetEnvironmentVariable("PORT"); if (!string.IsNullOrEmpty(s) && int.TryParse(s, out v)) srv.Port = v;
                s = Environment.GetEnvironmentVariable("OMV_HOST"); if (!string.IsNullOrEmpty(s)) srv.Host = s;
                s = Environment.GetEnvironmentVariable("OMV_API_KEY"); if (!string.IsNullOrEmpty(s)) srv.ApiKey = s;
                s = Environment.GetEnvironmentVariable("OMV_CORS_ORIGIN"); if (!string.IsNullOrEmpty(s)) srv.CorsOrigin = s;
                s = Environment.GetEnvironmentVariable("OMV_PUBLIC_DIR"); if (!string.IsNullOrEmpty(s)) srv.PublicDir = s;
                s = Environment.GetEnvironmentVariable("OMV_FILES_DIR"); if (!string.IsNullOrEmpty(s)) srv.FilesDir = s;
                s = Environment.GetEnvironmentVariable("OMV_RATE_LIMIT"); if (!string.IsNullOrEmpty(s) && int.TryParse(s, out v)) srv.RateLimitPerMin = v;
                if (Environment.GetEnvironmentVariable("OMV_ALLOW_PROXY") == "1") srv.AllowProxy = true;
                s = Environment.GetEnvironmentVariable("OMV_PROXY_ALLOWLIST"); if (!string.IsNullOrEmpty(s)) foreach (string h in s.Split(',')) if (h.Trim().Length > 0) srv.ProxyAllowlist.Add(h.Trim());
                for (int i = 1; i < args.Length; i++) {
                    if (args[i] == "--port" && i + 1 < args.Length) srv.Port = int.Parse(args[++i]);
                    else if (args[i] == "--host" && i + 1 < args.Length) srv.Host = args[++i];
                    else if (args[i] == "--dir" && i + 1 < args.Length) { srv.FilesDir = args[++i]; srv.PublicDir = srv.FilesDir; }
                    else if (args[i] == "--public" && i + 1 < args.Length) srv.PublicDir = args[++i];
                    else if (args[i] == "--api-key" && i + 1 < args.Length) srv.ApiKey = args[++i];
                    else if (args[i] == "--cors" && i + 1 < args.Length) srv.CorsOrigin = args[++i];
                    else if (args[i] == "--rate-limit" && i + 1 < args.Length) srv.RateLimitPerMin = int.Parse(args[++i]);
                    else if (args[i] == "--allow-proxy" && i + 1 < args.Length) { srv.AllowProxy = true; foreach (string h in args[++i].Split(',')) if (h.Trim().Length > 0) srv.ProxyAllowlist.Add(h.Trim()); }
                }
                srv.Run(); return 0;
            }
            if (mode == "--http") {
                if (args.Length < 3) { Console.Error.WriteLine("usage: ompivec --http <GET|POST|PUT|DELETE> <url> [--body json] [--header \"K: V\"]"); return 1; }
                string m = args[1], u = args[2], body = ""; Dictionary<string, string> h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 3; i < args.Length; i++) {
                    if (args[i] == "--body" && i + 1 < args.Length) body = args[++i];
                    else if (args[i] == "--header" && i + 1 < args.Length) { string hv = args[++i]; int co = hv.IndexOf(':'); if (co > 0) h[hv.Substring(0, co).Trim()] = hv.Substring(co + 1).Trim(); }
                }
                OmvHttpResponse r = OmvHttpClient.Request(m, u, body, h, 15000);
                Console.WriteLine("HTTP " + r.Status); Console.WriteLine(r.Body);
                return (r.Status >= 200 && r.Status < 400) ? 0 : 1;
            }
            if (mode == "--json") {
                if (args.Length < 2) { Console.Error.WriteLine("usage: ompivec --json <file_or_json> [--get path]"); return 1; }
                string src = File.Exists(args[1]) ? File.ReadAllText(args[1], Encoding.UTF8) : args[1]; object p; string e;
                if (!OmvJson.TryValidate(src, out p, out e)) { Console.Error.WriteLine("INVALID JSON: " + e); return 1; }
                string gp = ""; for (int i = 2; i < args.Length - 1; i++) if (args[i] == "--get") gp = args[i + 1];
                Console.WriteLine(gp.Length > 0 ? OmvJson.Stringify(OmvJson.GetPath(p, gp)) : OmvJson.Stringify(p)); return 0;
            }
            if (mode == "--ws-ping") {
                if (args.Length < 2) { Console.Error.WriteLine("usage: ompivec --ws-ping <ws://host:port/ws> [msg]"); return 1; }
                Console.WriteLine(OmvWsClient.PingUrl(args[1], args.Length >= 3 ? args[2] : "{\"op\":\"ping\"}")); return 0;
            }
            return 1;
        } catch (Exception ex) { Console.Error.WriteLine("net error: " + ex.Message); return 1; }
    }
}
#define _POSIX_C_SOURCE 200809L
#define _DEFAULT_SOURCE
#include <arpa/inet.h>
#include <ctype.h>
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <netdb.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <pthread.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/select.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

#define MAX_WS_CLIENTS 128
#define MAX_WS_FRAME   1048576u
#define MAX_BODY_SIZE  2097152u
#define RATE_SLOTS     256

static volatile sig_atomic_t g_running = 1;
static time_t g_start_ts;
static char g_host[64] = "0.0.0.0", g_pub_dir[PATH_MAX] = ".", g_files_dir[PATH_MAX] = ".";
static char g_api_key[256] = "", g_cors[256] = "*", g_proxy_allow[1024] = "";
static int g_port = 8080, g_rate_limit = 120, g_allow_proxy = 0, g_active_conns = 0;
static unsigned long g_req_count = 0, g_ws_msgs = 0, g_next_ws_id = 1;

typedef struct { int active, fd; unsigned long id; char room[65]; pthread_mutex_t w_mtx; } ws_cli_t;
static ws_cli_t g_ws[MAX_WS_CLIENTS];
static pthread_mutex_t g_hub_mtx = PTHREAD_MUTEX_INITIALIZER;
static pthread_mutex_t g_stat_mtx = PTHREAD_MUTEX_INITIALIZER;
static pthread_mutex_t g_rate_mtx = PTHREAD_MUTEX_INITIALIZER;
typedef struct { char ip[64]; time_t win_start; int count; } rate_slot_t;
static rate_slot_t g_rates[RATE_SLOTS];

static _Thread_local int t_is_head = 0;
static void on_sig(int s) { (void)s; g_running = 0; }
static void send_http(int fd, int code, const char *reason, const char *ct, const void *body, size_t blen, const char *extra);
static void send_json(int fd, int code, const char *reason, const char *j);
static int hdr_get(const char *hdrs, const char *name, char *out, size_t cap);
static const char *mime_of(const char *p);
static uint32_t rol32(uint32_t v, int n) { return (v << n) | (v >> (32 - n)); }

static void sha1(const uint8_t *msg, size_t len, uint8_t out[20]) {
    uint32_t h0 = 0x67452301u, h1 = 0xEFCDAB89u, h2 = 0x98BADCFEu, h3 = 0x10325476u, h4 = 0xC3D2E1F0u;
    size_t ml = len + 9, plen = (ml + 63u) & ~63u;
    uint8_t *buf = (uint8_t *)calloc(1, plen); if (!buf) return;
    memcpy(buf, msg, len); buf[len] = 0x80;
    uint64_t bits = (uint64_t)len * 8ULL;
    for (int i = 0; i < 8; i++) buf[plen - 1 - i] = (uint8_t)(bits >> (i * 8));
    for (size_t off = 0; off < plen; off += 64) {
        uint32_t w[80];
        for (int i = 0; i < 16; i++)
            w[i] = ((uint32_t)buf[off+i*4]<<24)|((uint32_t)buf[off+i*4+1]<<16)|((uint32_t)buf[off+i*4+2]<<8)|buf[off+i*4+3];
        for (int i = 16; i < 80; i++) w[i] = rol32(w[i-3]^w[i-8]^w[i-14]^w[i-16], 1);
        uint32_t a=h0,b=h1,c=h2,d=h3,e=h4;
        for (int i = 0; i < 80; i++) {
            uint32_t f, k;
            if (i < 20) { f=(b&c)|((~b)&d); k=0x5A827999u; }
            else if (i < 40) { f=b^c^d; k=0x6ED9EBA1u; }
            else if (i < 60) { f=(b&c)|(b&d)|(c&d); k=0x8F1BBCDCu; }
            else { f=b^c^d; k=0xCA62C1D6u; }
            uint32_t t = rol32(a,5)+f+e+k+w[i]; e=d; d=c; c=rol32(b,30); b=a; a=t;
        }
        h0+=a; h1+=b; h2+=c; h3+=d; h4+=e;
    }
    free(buf);
    uint32_t hs[5] = {h0,h1,h2,h3,h4};
    for (int i = 0; i < 5; i++) { out[i*4]=(uint8_t)(hs[i]>>24); out[i*4+1]=(uint8_t)(hs[i]>>16); out[i*4+2]=(uint8_t)(hs[i]>>8); out[i*4+3]=(uint8_t)hs[i]; }
}

static void b64_enc(const uint8_t *in, size_t len, char *out) {
    static const char T[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    size_t i = 0, j = 0;
    while (i < len) {
        uint32_t a = in[i++], b = (i < len) ? in[i++] : 0, c = (i < len) ? in[i++] : 0;
        uint32_t t = (a << 16) | (b << 8) | c;
        out[j++] = T[(t >> 18) & 63]; out[j++] = T[(t >> 12) & 63];
        out[j++] = (i > len + 1) ? '=' : T[(t >> 6) & 63];
        out[j++] = (i > len) ? '=' : T[t & 63];
    }
    out[j] = '\0';
}

static void ws_accept_key(const char *k, char out[32]) {
    char cat[256]; snprintf(cat, sizeof(cat), "%s258EAFA5-E914-47DA-95CA-C5AB0DC85B11", k);
    uint8_t dig[20]; sha1((const uint8_t *)cat, strlen(cat), dig); b64_enc(dig, 20, out);
}

static void json_escape(const char *s, char *out, size_t cap) {
    size_t j = 0;
    for (size_t i = 0; s && s[i] && j + 7 < cap; i++) {
        unsigned char c = (unsigned char)s[i];
        if (c == '"' || c == '\\') { out[j++] = '\\'; out[j++] = (char)c; }
        else if (c == '\n') { out[j++] = '\\'; out[j++] = 'n'; }
        else if (c == '\r') { out[j++] = '\\'; out[j++] = 'r'; }
        else if (c == '\t') { out[j++] = '\\'; out[j++] = 't'; }
        else if (c < 0x20) j += (size_t)snprintf(out + j, cap - j, "\\u%04x", c);
        else out[j++] = (char)c;
    }
    out[j] = '\0';
}

static const char *j_ws(const char *p) { while (*p==' '||*p=='\t'||*p=='\r'||*p=='\n') p++; return p; }
static const char *j_str(const char *p) {
    if (*p != '"') return NULL; p++;
    while (*p) {
        if (*p == '"') return p + 1;
        if ((unsigned char)*p < 0x20) return NULL;
        if (*p == '\\') {
            p++; if (!*p) return NULL;
            if (*p == 'u') { for (int k=0;k<4;k++) if (!isxdigit((unsigned char)p[1+k])) return NULL; p += 4; }
            else if (!strchr("\"\\/bfnrt", *p)) return NULL;
        }
        p++;
    }
    return NULL;
}
static const char *j_val(const char *p, int depth) {
    if (depth > 64) return NULL; p = j_ws(p);
    if (*p == '"') return j_str(p);
    if (*p == '{') {
        p = j_ws(p + 1); if (*p == '}') return p + 1;
        for (;;) {
            p = j_ws(p); p = j_str(p); if (!p) return NULL;
            p = j_ws(p); if (*p != ':') return NULL;
            p = j_val(p + 1, depth + 1); if (!p) return NULL;
            p = j_ws(p); if (*p == '}') return p + 1;
            if (*p != ',') return NULL; p++;
        }
    }
    if (*p == '[') {
        p = j_ws(p + 1); if (*p == ']') return p + 1;
        for (;;) {
            p = j_val(p, depth + 1); if (!p) return NULL;
            p = j_ws(p); if (*p == ']') return p + 1;
            if (*p != ',') return NULL; p++;
        }
    }
    if (!strncmp(p, "true", 4)) return p + 4;
    if (!strncmp(p, "false", 5)) return p + 5;
    if (!strncmp(p, "null", 4)) return p + 4;
    if (*p == '-' || isdigit((unsigned char)*p)) {
        if (*p == '-') p++;
        if (*p == '0') p++; else if (isdigit((unsigned char)*p)) while (isdigit((unsigned char)*p)) p++; else return NULL;
        if (*p == '.') { p++; if (!isdigit((unsigned char)*p)) return NULL; while (isdigit((unsigned char)*p)) p++; }
        if (*p == 'e' || *p == 'E') { p++; if (*p=='+'||*p=='-') p++; if (!isdigit((unsigned char)*p)) return NULL; while (isdigit((unsigned char)*p)) p++; }
        return p;
    }
    return NULL;
}
static int json_valid(const char *s) { const char *e = j_val(s, 0); return e && *j_ws(e) == '\0'; }
static int json_get_str(const char *s, const char *key, char *out, size_t cap) {
    const char *p = j_ws(s); if (*p != '{') return 0; p++;
    size_t kl = strlen(key);
    for (;;) {
        p = j_ws(p); if (*p != '"') return 0;
        const char *ks = p + 1, *ke = j_str(p); if (!ke) return 0;
        int match = ((size_t)((ke - 1) - ks) == kl && !memcmp(ks, key, kl));
        p = j_ws(ke); if (*p != ':') return 0; p = j_ws(p + 1);
        if (match && *p == '"') {
            p++; size_t j = 0;
            while (*p && *p != '"' && j + 1 < cap) {
                if (*p == '\\' && p[1]) { p++; switch (*p) { case 'n': out[j++]='\n'; break; case 'r': out[j++]='\r'; break; case 't': out[j++]='\t'; break; case 'u': if (isxdigit((unsigned char)p[1])&&isxdigit((unsigned char)p[2])&&isxdigit((unsigned char)p[3])&&isxdigit((unsigned char)p[4])) { char hx[5]={p[1],p[2],p[3],p[4],0}; unsigned cp=(unsigned)strtoul(hx,NULL,16); p+=4; if(cp<128) out[j++]=(char)cp; else out[j++]='?'; } break; default: out[j++]=*p; break; } }
                else out[j++] = *p;
                p++;
            }
            out[j] = '\0'; return 1;
        }
        p = j_val(p, 1); if (!p) return 0; p = j_ws(p);
        if (*p == ',') { p++; continue; }
        return 0;
    }
}

static int send_all(int fd, const void *buf, size_t n) {
    const uint8_t *p = (const uint8_t *)buf; size_t s = 0;
    while (s < n) { ssize_t w = send(fd, p + s, n - s, 0); if (w <= 0) return -1; s += (size_t)w; }
    return 0;
}
static int recv_exact(int fd, uint8_t *buf, size_t n) {
    size_t r = 0;
    while (r < n) { ssize_t k = recv(fd, buf + r, n - r, 0); if (k <= 0) return -1; r += (size_t)k; }
    return 0;
}
static int ws_send(int fd, uint8_t op, const void *data, size_t len) {
    uint8_t h[10]; size_t hl = 2; h[0] = (uint8_t)(0x80 | (op & 0x0F));
    if (len < 126) h[1] = (uint8_t)len;
    else if (len <= 65535) { h[1] = 126; h[2] = (uint8_t)(len >> 8); h[3] = (uint8_t)len; hl = 4; }
    else { h[1] = 127; for (int i = 0; i < 8; i++) h[2+i] = (uint8_t)((uint64_t)len >> ((7-i)*8)); hl = 10; }
    if (send_all(fd, h, hl) < 0) return -1;
    return len ? send_all(fd, data, len) : 0;
}
static int ws_broadcast(const char *room, uint8_t op, const void *data, size_t len) {
    int sent = 0;
    pthread_mutex_lock(&g_hub_mtx);
    for (int i = 0; i < MAX_WS_CLIENTS; i++) {
        if (g_ws[i].active && !strcmp(g_ws[i].room, room)) {
            pthread_mutex_lock(&g_ws[i].w_mtx);
            if (ws_send(g_ws[i].fd, op, data, len) == 0) sent++; else shutdown(g_ws[i].fd, SHUT_RDWR);
            pthread_mutex_unlock(&g_ws[i].w_mtx);
        }
    }
    pthread_mutex_unlock(&g_hub_mtx);
    return sent;
}
static void send_file_smart(int fd, const char *full, const char *hdrs, const char *extra) {
    struct stat st; if (stat(full, &st) != 0 || !S_ISREG(st.st_mode)) { send_json(fd, 404, "Not Found", "{\"error\":\"unavailable\"}"); return; }
    char etag[96], inm[128] = "", rng[128] = "", ext[384];
    snprintf(etag, sizeof(etag), "\"%llx-%llx\"", (unsigned long long)st.st_size, (unsigned long long)st.st_mtime);
    if (hdr_get(hdrs, "If-None-Match", inm, sizeof(inm)) && !strcmp(inm, etag)) {
        snprintf(ext, sizeof(ext), "ETag: %s\r\n%s", etag, extra ? extra : "");
        send_http(fd, 304, "Not Modified", mime_of(full), "", 0, ext); return;
    }
    long long total = (long long)st.st_size;
    if (hdr_get(hdrs, "Range", rng, sizeof(rng)) && !strncasecmp(rng, "bytes=", 6) && total > 0) {
        long long a = 0, b = total - 1; const char *ds = strchr(rng + 6, '-');
        if (ds) {
            if (rng[6] == '-') { long long suf = atoll(ds + 1); a = (suf > 0 && suf < total) ? total - suf : 0; }
            else { a = atoll(rng + 6); if (ds[1]) b = atoll(ds + 1); }
            if (a < 0 || a >= total || b < a) { snprintf(ext, sizeof(ext), "Content-Range: bytes */%lld\r\n", total); send_http(fd, 416, "Range Not Satisfiable", "text/plain", "", 0, ext); return; }
            if (b >= total) b = total - 1;
            size_t len = (size_t)((b - a + 1 > (long long)MAX_BODY_SIZE) ? (long long)MAX_BODY_SIZE : (b - a + 1));
            b = a + (long long)len - 1;
            FILE *f = fopen(full, "rb"); uint8_t *fb = f ? (uint8_t *)malloc(len) : NULL;
            if (f && fb) {
                fseeko(f, (off_t)a, SEEK_SET); size_t rd = fread(fb, 1, len, f);
                snprintf(ext, sizeof(ext), "ETag: %s\r\nAccept-Ranges: bytes\r\nContent-Range: bytes %lld-%lld/%lld\r\n%s", etag, a, b, total, extra ? extra : "");
                send_http(fd, 206, "Partial Content", mime_of(full), fb, rd, ext);
            }
            free(fb); if (f) fclose(f); return;
        }
    }
    if (total > (long long)MAX_BODY_SIZE) { send_json(fd, 413, "Payload Too Large", "{\"error\":\"use_range_header\"}"); return; }
    FILE *f = fopen(full, "rb"); uint8_t *fb = f ? (uint8_t *)malloc((size_t)total + 1) : NULL;
    if (f && fb) {
        size_t rd = fread(fb, 1, (size_t)total, f);
        snprintf(ext, sizeof(ext), "ETag: %s\r\nAccept-Ranges: bytes\r\n%s", etag, extra ? extra : "");
        send_http(fd, 200, "OK", mime_of(full), fb, rd, ext);
    }
    free(fb); if (f) fclose(f);
}

static void send_http(int fd, int code, const char *reason, const char *ct, const void *body, size_t blen, const char *extra) {
    char hdr[1024];
    int hl = snprintf(hdr, sizeof(hdr),
        "HTTP/1.1 %d %s\r\nContent-Type: %s\r\nContent-Length: %zu\r\n"
        "Access-Control-Allow-Origin: %s\r\nAccess-Control-Allow-Methods: GET, POST, PUT, DELETE, OPTIONS\r\n"
        "Access-Control-Allow-Headers: Content-Type, Authorization, X-API-Key\r\n"
        "X-Content-Type-Options: nosniff\r\nConnection: close\r\n%s\r\n",
        code, reason, ct, blen, g_cors, extra ? extra : "");
    send_all(fd, hdr, (size_t)hl); if (!t_is_head && blen) send_all(fd, body, blen);
}
static void send_json(int fd, int code, const char *reason, const char *j) { send_http(fd, code, reason, "application/json; charset=utf-8", j, strlen(j), NULL); }

static void url_decode(const char *src, char *dst, size_t cap) {
    size_t j = 0;
    for (size_t i = 0; src[i] && j + 1 < cap; i++) {
        if (src[i]=='%' && isxdigit((unsigned char)src[i+1]) && isxdigit((unsigned char)src[i+2])) {
            char hx[3] = {src[i+1], src[i+2], 0}; dst[j++] = (char)strtol(hx, NULL, 16); i += 2;
        } else dst[j++] = (src[i] == '+') ? ' ' : src[i];
    }
    dst[j] = '\0';
}
static int query_get(const char *qs, const char *key, char *out, size_t cap) {
    size_t kl = strlen(key); const char *p = qs;
    while (p && *p) {
        const char *amp = strchr(p, '&'); size_t sl = amp ? (size_t)(amp - p) : strlen(p);
        if (sl > kl && !strncmp(p, key, kl) && p[kl] == '=') {
            char tmp[PATH_MAX]; size_t vl = sl - kl - 1; if (vl >= sizeof(tmp)) vl = sizeof(tmp) - 1;
            memcpy(tmp, p + kl + 1, vl); tmp[vl] = '\0'; url_decode(tmp, out, cap); return 1;
        }
        p = amp ? amp + 1 : NULL;
    }
    return 0;
}
static int hdr_get(const char *hdrs, const char *name, char *out, size_t cap) {
    size_t nl = strlen(name); const char *p = hdrs;
    while (p && *p) {
        const char *eol = strstr(p, "\r\n"); if (!eol) break;
        if (!strncasecmp(p, name, nl) && p[nl] == ':') {
            p += nl + 1; while (p < eol && (*p == ' ' || *p == '\t')) p++;
            size_t vl = (size_t)(eol - p); if (vl >= cap) vl = cap - 1;
            memcpy(out, p, vl); out[vl] = '\0'; return 1;
        }
        p = eol + 2;
    }
    return 0;
}
static int safe_resolve(const char *root, const char *rel, char out[PATH_MAX]) {
    if (!rel || !*rel || rel[0] == '/') return 0;
    char cand[PATH_MAX * 2]; snprintf(cand, sizeof(cand), "%s/%s", root, rel);
    if (!realpath(cand, out)) return 0;
    if (!strcmp(root, "/")) return 1;
    size_t rl = strlen(root);
    return !strncmp(out, root, rl) && (out[rl] == '/' || out[rl] == '\0');
}
static const char *mime_of(const char *p) {
    const char *e = strrchr(p, '.'); if (!e) return "application/octet-stream";
    if (!strcasecmp(e,".html")||!strcasecmp(e,".htm")) return "text/html; charset=utf-8";
    if (!strcasecmp(e,".css")) return "text/css; charset=utf-8";
    if (!strcasecmp(e,".js")) return "application/javascript; charset=utf-8";
    if (!strcasecmp(e,".json")) return "application/json; charset=utf-8";
    if (!strcasecmp(e,".png")) return "image/png"; if (!strcasecmp(e,".jpg")||!strcasecmp(e,".jpeg")) return "image/jpeg";
    if (!strcasecmp(e,".svg")) return "image/svg+xml"; if (!strcasecmp(e,".ico")) return "image/x-icon";
    if (!strcasecmp(e,".wav")) return "audio/wav"; if (!strcasecmp(e,".mp3")) return "audio/mpeg";
    return "text/plain; charset=utf-8";
}
static int check_auth(const char *hdrs, const char *qs) {
    if (!g_api_key[0]) return 1;
    char v[512];
    if (hdr_get(hdrs, "Authorization", v, sizeof(v)) && !strncasecmp(v, "Bearer ", 7)) { const char *tk = v + 7; while (*tk == ' ') tk++; if (!strcmp(tk, g_api_key)) return 1; }
    if (hdr_get(hdrs, "X-API-Key", v, sizeof(v)) && !strcmp(v, g_api_key)) return 1;
    if (query_get(qs, "key", v, sizeof(v)) && !strcmp(v, g_api_key)) return 1;
    return 0;
}
static int check_rate(const char *ip) {
    if (g_rate_limit <= 0) return 1;
    time_t now = time(NULL); int pick = 0;
    pthread_mutex_lock(&g_rate_mtx);
    for (int i = 0; i < RATE_SLOTS; i++) {
        if (!strcmp(g_rates[i].ip, ip)) {
            if (now - g_rates[i].win_start >= 60) { g_rates[i].win_start = now; g_rates[i].count = 0; }
            int ok = (++g_rates[i].count <= g_rate_limit);
            pthread_mutex_unlock(&g_rate_mtx); return ok;
        }
        if (g_rates[i].win_start < g_rates[pick].win_start) pick = i;
    }
    snprintf(g_rates[pick].ip, 64, "%s", ip); g_rates[pick].win_start = now; g_rates[pick].count = 1;
    pthread_mutex_unlock(&g_rate_mtx); return 1;
}
static int host_allowed(const char *host) {
    const char *p = g_proxy_allow; size_t hl = strlen(host);
    while (*p) {
        while (*p == ' ' || *p == ',') p++;
        const char *c = strchr(p, ','); size_t tl = c ? (size_t)(c - p) : strlen(p);
        while (tl > 0 && p[tl - 1] == ' ') tl--;
        if (tl == hl && !strncasecmp(p, host, hl)) return 1;
        p = c ? c + 1 : p + tl;
    }
    return 0;
}
static int ws_count(void) {
    int c = 0; pthread_mutex_lock(&g_hub_mtx);
    for (int i = 0; i < MAX_WS_CLIENTS; i++) if (g_ws[i].active) c++;
    pthread_mutex_unlock(&g_hub_mtx); return c;
}

static void sanitize_room(const char *in, char out[65]) {
    size_t j = 0;
    for (size_t i = 0; in && in[i] && j < 64; i++) {
        unsigned char c = (unsigned char)in[i];
        if (isalnum(c) || c == '_' || c == '-' || c == '.') out[j++] = (char)c;
    }
    if (j == 0) { memcpy(out, "default", 8); } else out[j] = '\0';
}
static int json_get_raw(const char *s, const char *key, char *out, size_t cap) {
    const char *p = j_ws(s); if (*p != '{') return 0; p++; size_t kl = strlen(key);
    for (;;) {
        p = j_ws(p); if (*p != '"') return 0;
        const char *ks = p + 1, *ke = j_str(p); if (!ke) return 0;
        int match = ((size_t)((ke - 1) - ks) == kl && !memcmp(ks, key, kl));
        p = j_ws(ke); if (*p != ':') return 0; p = j_ws(p + 1);
        const char *ve = j_val(p, 1); if (!ve) return 0;
        if (match) {
            if (*p == '"') return json_get_str(s, key, out, cap);
            size_t vl = (size_t)(ve - p); if (vl >= cap) vl = cap - 1;
            memcpy(out, p, vl); out[vl] = '\0'; return 1;
        }
        p = j_ws(ve); if (*p == ',') { p++; continue; } return 0;
    }
}
static void handle_ws(int fd, const char *ws_key, const char *room) {
    char acc[32], hs[256]; ws_accept_key(ws_key, acc);
    int hl = snprintf(hs, sizeof(hs), "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: %s\r\n\r\n", acc);
    if (send_all(fd, hs, (size_t)hl) < 0) return;
    struct timeval tv = {0, 0}; setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof(tv));
    int slot = -1;
    pthread_mutex_lock(&g_hub_mtx);
    for (int i = 0; i < MAX_WS_CLIENTS; i++) if (!g_ws[i].active) {
        slot = i; g_ws[i].active = 1; g_ws[i].fd = fd; g_ws[i].id = g_next_ws_id++;
        sanitize_room(room, g_ws[i].room); break;
    }
    pthread_mutex_unlock(&g_hub_mtx);
    if (slot < 0) { ws_send(fd, 0x8, NULL, 0); return; }

    uint8_t *frag = NULL; size_t flen = 0; uint8_t fop = 0;
    while (g_running) {
        uint8_t h2[2]; if (recv_exact(fd, h2, 2) < 0) break;
        int fin = (h2[0] & 0x80) != 0, masked = (h2[1] & 0x80) != 0; uint8_t op = h2[0] & 0x0F; uint64_t plen = h2[1] & 0x7F;
        if (!masked) { ws_send(fd, 0x8, NULL, 0); break; }
        if (plen == 126) { uint8_t b[2]; if (recv_exact(fd, b, 2) < 0) break; plen = ((uint64_t)b[0]<<8)|b[1]; }
        else if (plen == 127) { uint8_t b[8]; if (recv_exact(fd, b, 8) < 0) break; plen = 0; for (int i=0;i<8;i++) plen=(plen<<8)|b[i]; }
        if (plen > MAX_WS_FRAME) { ws_send(fd, 0x8, NULL, 0); break; }
        uint8_t mk[4]; if (recv_exact(fd, mk, 4) < 0) break;
        uint8_t *data = (uint8_t *)malloc((size_t)plen + 1); if (!data) break;
        if (plen && recv_exact(fd, data, (size_t)plen) < 0) { free(data); break; }
        for (size_t i = 0; i < plen; i++) data[i] ^= mk[i & 3];
        data[plen] = 0;
        if (op == 0x8) { pthread_mutex_lock(&g_ws[slot].w_mtx); ws_send(fd, 0x8, NULL, 0); pthread_mutex_unlock(&g_ws[slot].w_mtx); free(data); break; }
        if (op == 0x9) { pthread_mutex_lock(&g_ws[slot].w_mtx); ws_send(fd, 0xA, data, (size_t)plen); pthread_mutex_unlock(&g_ws[slot].w_mtx); free(data); continue; }
        if (op == 0xA) { free(data); continue; }
        if (op == 0x0) {
            if (flen + plen > MAX_WS_FRAME) { free(data); break; }
            uint8_t *nf = (uint8_t *)realloc(frag, flen + (size_t)plen + 1); if (!nf) { free(data); break; }
            frag = nf; memcpy(frag + flen, data, (size_t)plen); flen += (size_t)plen; frag[flen] = 0; free(data);
            if (!fin) continue; data = frag; plen = flen; op = fop; frag = NULL; flen = 0;
        } else if (!fin) { free(frag); frag = data; flen = (size_t)plen; fop = op; continue; }

        pthread_mutex_lock(&g_stat_mtx); g_ws_msgs++; unsigned long total_m = g_ws_msgs; pthread_mutex_unlock(&g_stat_mtx);
        if (op == 0x2) { ws_broadcast(g_ws[slot].room, 0x2, data, (size_t)plen); free(data); continue; }
        char cmd[64] = "", nr[65] = "", reply[512];
        if (json_valid((const char *)data) && json_get_str((const char *)data, "op", cmd, sizeof(cmd))) {
            if (!strcmp(cmd, "ping")) snprintf(reply, sizeof(reply), "{\"op\":\"pong\",\"ts\":%ld}", (long)time(NULL));
            else if (!strcmp(cmd, "join")) {
                char joined[65];
                pthread_mutex_lock(&g_hub_mtx);
                if (json_get_str((const char *)data, "room", nr, sizeof(nr)) && nr[0]) sanitize_room(nr, g_ws[slot].room);
                snprintf(joined, sizeof(joined), "%s", g_ws[slot].room);
                pthread_mutex_unlock(&g_hub_mtx);
                snprintf(reply, sizeof(reply), "{\"op\":\"joined\",\"room\":\"%s\"}", joined);
            } else if (!strcmp(cmd, "broadcast")) {
                char raw_tr[65] = "", tr[65];
                if (json_get_str((const char *)data, "room", raw_tr, sizeof(raw_tr)) && raw_tr[0]) sanitize_room(raw_tr, tr);
                else { pthread_mutex_lock(&g_hub_mtx); snprintf(tr, sizeof(tr), "%s", g_ws[slot].room); pthread_mutex_unlock(&g_hub_mtx); }
                char *esc = (char *)malloc((size_t)plen * 2 + 16);
                if (esc) {
                    json_escape((const char *)data, esc, (size_t)plen * 2 + 16);
                    size_t bl = strlen(esc) + 192; char *ev = (char *)malloc(bl);
                    if (ev) {
                        int el = snprintf(ev, bl, "{\"op\":\"event\",\"room\":\"%s\",\"from\":%lu,\"raw\":\"%s\",\"ts\":%ld}", tr, g_ws[slot].id, esc, (long)time(NULL));
                        ws_broadcast(tr, 0x1, ev, (size_t)el); free(ev);
                    }
                    free(esc);
                }
                free(data); continue;
            } else if (!strcmp(cmd, "stats")) {
                snprintf(reply, sizeof(reply), "{\"op\":\"stats\",\"ws_clients\":%d,\"ws_messages\":%lu,\"uptime_s\":%ld}", ws_count(), total_m, (long)(time(NULL) - g_start_ts));
            } else snprintf(reply, sizeof(reply), "{\"op\":\"ack\",\"room\":\"%s\",\"bytes\":%llu,\"ts\":%ld}", g_ws[slot].room, (unsigned long long)plen, (long)time(NULL));
        } else snprintf(reply, sizeof(reply), "{\"op\":\"ack\",\"room\":\"%s\",\"bytes\":%llu,\"ts\":%ld}", g_ws[slot].room, (unsigned long long)plen, (long)time(NULL));
        pthread_mutex_lock(&g_ws[slot].w_mtx); ws_send(fd, 0x1, reply, strlen(reply)); pthread_mutex_unlock(&g_ws[slot].w_mtx);
        free(data);
    }
    free(frag);
    pthread_mutex_lock(&g_hub_mtx); g_ws[slot].active = 0; g_ws[slot].fd = -1; pthread_mutex_unlock(&g_hub_mtx);
}

static void handle_proxy(int fd, const char *body) {
    char url[512] = "", method[16] = "GET";
    if (!json_valid(body) || !json_get_str(body, "url", url, sizeof(url))) { send_json(fd, 400, "Bad Request", "{\"error\":\"invalid_url\"}"); return; }
    json_get_str(body, "method", method, sizeof(method));
    if (strcmp(method,"GET") && strcmp(method,"POST") && strcmp(method,"PUT") && strcmp(method,"DELETE") && strcmp(method,"PATCH") && strcmp(method,"HEAD")) { send_json(fd, 400, "Bad Request", "{\"error\":\"invalid_method\"}"); return; }
    if (strpbrk(url, "\r\n")) { send_json(fd, 400, "Bad Request", "{\"error\":\"invalid_url\"}"); return; }
    int is_https = !strncmp(url, "https://", 8);
    if (!is_https && strncmp(url, "http://", 7)) { send_json(fd, 400, "Bad Request", "{\"error\":\"invalid_scheme\"}"); return; }
    char host[256] = "", port[16] = "80", path[384] = "/";
    if (is_https) snprintf(port, sizeof(port), "443");
    const char *hp = url + (is_https ? 8 : 7), *sl = strchr(hp, '/');
    size_t hl = sl ? (size_t)(sl - hp) : strlen(hp);
    if (hl >= sizeof(host)) { send_json(fd, 400, "Bad Request", "{\"error\":\"host_too_long\"}"); return; }
    memcpy(host, hp, hl); host[hl] = '\0';
    if (sl) snprintf(path, sizeof(path), "%s", sl);
    char *co = strchr(host, ':'); if (co) { *co = '\0'; snprintf(port, sizeof(port), "%s", co + 1); }
    if (!host_allowed(host)) { send_json(fd, 403, "Forbidden", "{\"error\":\"host_not_allowlisted\"}"); return; }
    if (is_https) {
        char pbody_s[4096] = "", pauth_s[256] = "", ahdr_s[320] = "";
        int has_bs = json_get_raw(body, "body", pbody_s, sizeof(pbody_s));
        if (json_get_str(body, "auth", pauth_s, sizeof(pauth_s)) && pauth_s[0] && !strpbrk(pauth_s, "\r\n"))
            snprintf(ahdr_s, sizeof(ahdr_s), "Authorization: %s", pauth_s);
        int pfd[2]; if (pipe(pfd) != 0) { send_json(fd, 500, "Error", "{\"error\":\"pipe_failed\"}"); return; }
        pid_t pid = fork();
        if (pid < 0) { close(pfd[0]); close(pfd[1]); send_json(fd, 502, "Bad Gateway", "{\"error\":\"fork_failed\"}"); return; }
        if (pid == 0) {
            close(pfd[0]); dup2(pfd[1], STDOUT_FILENO); dup2(pfd[1], STDERR_FILENO); close(pfd[1]);
            char *av[20]; int ac = 0;
            av[ac++] = (char *)"curl"; av[ac++] = (char *)"-sS"; av[ac++] = (char *)"-i";
            av[ac++] = (char *)"--max-time"; av[ac++] = (char *)"10";
            av[ac++] = (char *)"--max-filesize"; av[ac++] = (char *)"65536";
            av[ac++] = (char *)"-X"; av[ac++] = method;
            if (ahdr_s[0]) { av[ac++] = (char *)"-H"; av[ac++] = ahdr_s; }
            if (has_bs && pbody_s[0]) { av[ac++] = (char *)"-H"; av[ac++] = (char *)"Content-Type: application/json"; av[ac++] = (char *)"--data-raw"; av[ac++] = pbody_s; }
            av[ac++] = url; av[ac] = NULL;
            execvp("curl", av); _exit(127);
        }
        close(pfd[1]);
        char *resp_s = (char *)malloc(65536); size_t got_s = 0; ssize_t n_s;
        while (resp_s && got_s < 65535 && (n_s = read(pfd[0], resp_s + got_s, 65535 - got_s)) > 0) got_s += (size_t)n_s;
        close(pfd[0]); int wst = 0; waitpid(pid, &wst, 0);
        if (!resp_s) { send_json(fd, 500, "Error", "{\"error\":\"oom\"}"); return; }
        resp_s[got_s] = '\0';
        if (got_s == 0 && (!WIFEXITED(wst) || WEXITSTATUS(wst) != 0)) { free(resp_s); send_json(fd, 502, "Bad Gateway", "{\"error\":\"https_upstream_failed\"}"); return; }
        char *esc_s = (char *)malloc(got_s * 2 + 16);
        if (esc_s) {
            json_escape(resp_s, esc_s, got_s * 2 + 16);
            char *out_s = (char *)malloc(strlen(esc_s) + 64);
            if (out_s) { snprintf(out_s, strlen(esc_s) + 64, "{\"raw\":\"%s\"}", esc_s); send_json(fd, 200, "OK", out_s); free(out_s); }
            free(esc_s);
        }
        free(resp_s); return;
    }
    struct addrinfo hints = {0}, *res = NULL; hints.ai_socktype = SOCK_STREAM;
    if (getaddrinfo(host, port, &hints, &res) != 0) { send_json(fd, 502, "Bad Gateway", "{\"error\":\"dns_failed\"}"); return; }
    int s = socket(res->ai_family, res->ai_socktype, res->ai_protocol);
    if (s < 0 || connect(s, res->ai_addr, res->ai_addrlen) < 0) { if (s >= 0) close(s); freeaddrinfo(res); send_json(fd, 502, "Bad Gateway", "{\"error\":\"connect_failed\"}"); return; }
    freeaddrinfo(res);
    struct timeval tv = {10, 0}; setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof(tv));
    char pbody[4096] = "", pauth[256] = "", ahdr[300] = "", bhdr[128] = "", req[1600];
    int has_b = json_get_raw(body, "body", pbody, sizeof(pbody));
    if (json_get_str(body, "auth", pauth, sizeof(pauth)) && pauth[0] && !strpbrk(pauth, "\r\n")) snprintf(ahdr, sizeof(ahdr), "Authorization: %s\r\n", pauth);
    if (has_b && pbody[0]) snprintf(bhdr, sizeof(bhdr), "Content-Type: application/json\r\nContent-Length: %zu\r\n", strlen(pbody));
    int rl = snprintf(req, sizeof(req), "%s %s HTTP/1.0\r\nHost: %s\r\nUser-Agent: ompivec/2.2.1\r\n%s%sConnection: close\r\n\r\n", method, path, host, ahdr, bhdr);
    send_all(s, req, (size_t)rl);
    if (has_b && pbody[0]) send_all(s, pbody, strlen(pbody));
    char *resp = (char *)malloc(65536); size_t got = 0; ssize_t n;
    while (resp && got < 65535 && (n = recv(s, resp + got, 65535 - got, 0)) > 0) got += (size_t)n;
    close(s); if (!resp) { send_json(fd, 500, "Error", "{\"error\":\"oom\"}"); return; }
    resp[got] = '\0';
    char *esc = (char *)malloc(got * 2 + 16);
    if (esc) {
        json_escape(resp, esc, got * 2 + 16);
        char *out = (char *)malloc(strlen(esc) + 64);
        if (out) { snprintf(out, strlen(esc) + 64, "{\"raw\":\"%s\"}", esc); send_json(fd, 200, "OK", out); free(out); }
        free(esc);
    }
    free(resp);
}

typedef struct { int fd; char ip[64]; } conn_arg_t;
static void *client_thread(void *arg) {
    conn_arg_t *ca = (conn_arg_t *)arg; int fd = ca->fd; char ip[64]; snprintf(ip, 64, "%s", ca->ip); free(ca);
    struct timeval tv = {20, 0}; setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof(tv)); setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &tv, sizeof(tv));
    int one = 1; setsockopt(fd, IPPROTO_TCP, TCP_NODELAY, &one, sizeof(one));
    char hdr[16385]; size_t hl = 0;
    while (hl < 16384) {
        ssize_t n = recv(fd, hdr + hl, 16384 - hl, 0); if (n <= 0) break;
        hl += (size_t)n; hdr[hl] = '\0'; if (strstr(hdr, "\r\n\r\n")) break;
    }
    char *hend = strstr(hdr, "\r\n\r\n"); if (!hend) goto done;
    *hend = '\0'; char *body0 = hend + 4; size_t body0_len = hl - (size_t)(body0 - hdr);
    char method[16] = "", target[1024] = "", path[1024] = "", qs[1024] = "", xff[128] = "";
    if (sscanf(hdr, "%15s %1023s", method, target) != 2) goto done;
    t_is_head = !strcmp(method, "HEAD");
    char *q = strchr(target, '?');
    if (q) { *q = '\0'; snprintf(qs, sizeof(qs), "%s", q + 1); }
    snprintf(path, sizeof(path), "%s", target);
    if (hdr_get(hdr, "X-Forwarded-For", xff, sizeof(xff))) { char *cm = strchr(xff, ','); if (cm) *cm = '\0'; if (xff[0]) snprintf(ip, 64, "%s", xff); }
    pthread_mutex_lock(&g_stat_mtx); g_req_count++; unsigned long rc = g_req_count; pthread_mutex_unlock(&g_stat_mtx);
    if (!check_rate(ip)) { send_http(fd, 429, "Too Many Requests", "application/json; charset=utf-8", "{\"error\":\"rate_limit\"}", 22, "Retry-After: 60\r\n"); goto done; }
    if (!strcmp(method, "OPTIONS")) { send_http(fd, 204, "No Content", "text/plain", "", 0, NULL); goto done; }
    char upg[64] = "", wsk[128] = "";
    if (!strcmp(path, "/ws") && hdr_get(hdr, "Upgrade", upg, sizeof(upg)) && !strcasecmp(upg, "websocket") && hdr_get(hdr, "Sec-WebSocket-Key", wsk, sizeof(wsk))) {
        if (!check_auth(hdr, qs)) { send_json(fd, 401, "Unauthorized", "{\"error\":\"unauthorized\"}"); goto done; }
        char room[65] = "default"; query_get(qs, "room", room, sizeof(room));
        handle_ws(fd, wsk, room); goto done;
    }
    char cls[32] = "", te[64] = ""; size_t clen = 0; if (hdr_get(hdr, "Content-Length", cls, sizeof(cls))) clen = (size_t)strtoul(cls, NULL, 10); else if (hdr_get(hdr, "Transfer-Encoding", te, sizeof(te)) && strstr(te, "chunked")) { send_json(fd, 411, "Length Required", "{\"error\":\"chunked_not_supported\"}"); goto done; }
    if (clen > MAX_BODY_SIZE) { send_json(fd, 413, "Payload Too Large", "{\"error\":\"body_too_large\"}"); goto done; }
    char *body = (char *)malloc(clen + 1); if (!body) goto done;
    size_t cp = (body0_len < clen) ? body0_len : clen; memcpy(body, body0, cp);
    if (cp < clen && recv_exact(fd, (uint8_t *)(body + cp), clen - cp) < 0) { free(body); goto done; }
    body[clen] = '\0';
    printf("{\"event\":\"http\",\"ip\":\"%s\",\"method\":\"%s\",\"path\":\"%s\"}\n", ip, method, path); fflush(stdout);

    if (!strcmp(path, "/health")) {
        char o[128]; snprintf(o, sizeof(o), "{\"status\":\"ok\",\"service\":\"ompivec\",\"uptime_s\":%ld}", (long)(time(NULL) - g_start_ts));
        send_json(fd, 200, "OK", o);
    } else if (!strcmp(path, "/metrics")) {
        char o[256]; pthread_mutex_lock(&g_stat_mtx); unsigned long wm = g_ws_msgs; pthread_mutex_unlock(&g_stat_mtx); snprintf(o, sizeof(o), "ompivec_uptime_seconds %ld\nompivec_requests_total %lu\nompivec_ws_clients %d\nompivec_ws_messages_total %lu\n", (long)(time(NULL) - g_start_ts), rc, ws_count(), wm);
        send_http(fd, 200, "OK", "text/plain; charset=utf-8", o, strlen(o), NULL);
    } else if (!strcmp(path, "/api/info")) {
        char o[256]; snprintf(o, sizeof(o), "{\"engine\":\"ompivec\",\"version\":\"2.2.1\",\"platform\":\"linux-c11\",\"uptime_s\":%ld,\"requests\":%lu,\"ws_clients\":%d,\"proxy_enabled\":%s}", (long)(time(NULL) - g_start_ts), rc, ws_count(), g_allow_proxy ? "true" : "false");
        send_json(fd, 200, "OK", o);
    } else if (!strcmp(path, "/api/json") && !strcmp(method, "POST")) {
        if (json_valid(body)) { char o[64]; snprintf(o, sizeof(o), "{\"valid\":true,\"bytes\":%zu}", clen); send_json(fd, 200, "OK", o); }
        else send_json(fd, 400, "Bad Request", "{\"valid\":false,\"error\":\"invalid_json\"}");
    } else if (!strcmp(path, "/api/files")) {
        if (!check_auth(hdr, qs)) send_json(fd, 401, "Unauthorized", "{\"error\":\"unauthorized\"}");
        else {
            DIR *d = opendir(g_files_dir);
            if (!d) send_json(fd, 500, "Error", "{\"error\":\"opendir_failed\"}");
            else {
                char out[65536]; size_t pos = (size_t)snprintf(out, sizeof(out), "{\"files\":["); int first = 1; struct dirent *de;
                while ((de = readdir(d)) != NULL && pos + 640 < sizeof(out)) {
                    if (de->d_name[0] == '.') continue;
                    char fp[PATH_MAX + 512]; snprintf(fp, sizeof(fp), "%s/%s", g_files_dir, de->d_name);
                    struct stat st; if (stat(fp, &st) == 0 && S_ISREG(st.st_mode)) {
                        char esc[512]; json_escape(de->d_name, esc, sizeof(esc));
                        pos += (size_t)snprintf(out + pos, sizeof(out) - pos, "%s{\"name\":\"%s\",\"size\":%lld}", first ? "" : ",", esc, (long long)st.st_size); first = 0;
                    }
                }
                closedir(d); snprintf(out + pos, sizeof(out) - pos, "]}"); send_json(fd, 200, "OK", out);
            }
        }
    } else if (!strcmp(path, "/api/ws/broadcast") && !strcmp(method, "POST")) {
        if (!check_auth(hdr, qs)) send_json(fd, 401, "Unauthorized", "{\"error\":\"unauthorized\"}");
        else if (!json_valid(body)) send_json(fd, 400, "Bad Request", "{\"error\":\"invalid_json\"}");
        else {
            char raw_r[65] = "default", room[65]; json_get_str(body, "room", raw_r, sizeof(raw_r)); sanitize_room(raw_r, room);
            char *esc = (char *)malloc(clen * 2 + 16);
            int sent = 0;
            if (esc) {
                json_escape(body, esc, clen * 2 + 16);
                size_t el = strlen(esc) + 192; char *ev = (char *)malloc(el);
                if (ev) { int n = snprintf(ev, el, "{\"op\":\"event\",\"room\":\"%s\",\"from\":\"api\",\"raw\":\"%s\",\"ts\":%ld}", room, esc, (long)time(NULL)); sent = ws_broadcast(room, 0x1, ev, (size_t)n); free(ev); }
                free(esc);
            }
            char o[192]; snprintf(o, sizeof(o), "{\"ok\":true,\"room\":\"%s\",\"sent\":%d}", room, sent); send_json(fd, 200, "OK", o);
        }
    } else if (!strcmp(path, "/api/file") || !strncmp(path, "/static/", 8)) {
        int is_api = !strcmp(path, "/api/file");
        if (is_api && !check_auth(hdr, qs)) send_json(fd, 401, "Unauthorized", "{\"error\":\"unauthorized\"}");
        else {
            char rel[PATH_MAX] = "", full[PATH_MAX];
            if (is_api) query_get(qs, "path", rel, sizeof(rel)); else url_decode(path + 8, rel, sizeof(rel));
            if (!safe_resolve(is_api ? g_files_dir : g_pub_dir, rel, full)) send_json(fd, 404, "Not Found", "{\"error\":\"file_not_found\"}");
            else send_file_smart(fd, full, hdr, is_api ? NULL : "Cache-Control: public, max-age=300\r\n");
        }
    } else if (!strcmp(path, "/api/omc")) {
        char rel[PATH_MAX] = "", full[PATH_MAX]; query_get(qs, "path", rel, sizeof(rel));
        if (!safe_resolve(g_files_dir, rel, full)) send_json(fd, 404, "Not Found", "{\"error\":\"file_not_found\"}");
        else {
            FILE *f = fopen(full, "rb"); uint8_t b[44];
            if (!f || fread(b, 1, 44, f) != 44 || memcmp(b, "OMCV", 4)) { if (f) fclose(f); send_json(fd, 400, "Bad Request", "{\"error\":\"invalid_omcv\"}"); }
            else {
                fclose(f); uint32_t ver, flg, orig, cmp, crc;
                memcpy(&ver, b+4, 4); memcpy(&flg, b+8, 4); memcpy(&orig, b+20, 4); memcpy(&cmp, b+28, 4); memcpy(&crc, b+40, 4);
                char o[192]; snprintf(o, sizeof(o), "{\"magic\":\"OMCV\",\"version\":%u,\"encrypted\":%s,\"orig_bytes\":%u,\"comp_bytes\":%u,\"crc32\":\"0x%08X\"}", ver, (flg & 0x10) ? "true" : "false", orig, cmp, crc);
                send_json(fd, 200, "OK", o);
            }
        }
    } else if (!strcmp(path, "/api/proxy") && !strcmp(method, "POST")) {
        if (!g_allow_proxy) send_json(fd, 403, "Forbidden", "{\"error\":\"proxy_disabled\"}");
        else if (!g_api_key[0] || !check_auth(hdr, qs)) send_json(fd, 401, "Unauthorized", "{\"error\":\"api_key_required\"}");
        else handle_proxy(fd, body);
    } else if (!strcmp(path, "/")) {
        char idx[PATH_MAX];
        if (safe_resolve(g_pub_dir, "index.html", idx)) {
            struct stat st; if (stat(idx, &st) == 0 && S_ISREG(st.st_mode)) {
                FILE *f = fopen(idx, "rb");
                if (f) { uint8_t *fb = (uint8_t *)malloc((size_t)st.st_size + 1); if (fb) { size_t rd = fread(fb, 1, (size_t)st.st_size, f); send_http(fd, 200, "OK", "text/html; charset=utf-8", fb, rd, NULL); free(fb); } fclose(f); free(body); goto done; }
            }
        }
        send_json(fd, 200, "OK", "{\"service\":\"ompivec\",\"version\":\"2.2.1\",\"endpoints\":[\"/health\",\"/metrics\",\"/api/info\",\"/api/json\",\"/api/files\",\"/api/file?path=\",\"/api/omc?path=\",\"/api/proxy\",\"/static/\",\"/ws?room=\"]}");
    } else send_json(fd, 404, "Not Found", "{\"error\":\"route_not_found\"}");
    free(body);
done:
    close(fd); pthread_mutex_lock(&g_stat_mtx); g_active_conns--; pthread_mutex_unlock(&g_stat_mtx); return NULL;
}

int main(void) {
    g_start_ts = time(NULL); signal(SIGPIPE, SIG_IGN);
    struct sigaction sa; memset(&sa, 0, sizeof(sa)); sa.sa_handler = on_sig;
    sigaction(SIGINT, &sa, NULL); sigaction(SIGTERM, &sa, NULL);
    for (int i = 0; i < MAX_WS_CLIENTS; i++) { g_ws[i].fd = -1; pthread_mutex_init(&g_ws[i].w_mtx, NULL); }
    const char *e;
    if ((e = getenv("PORT")) && atoi(e) > 0) g_port = atoi(e);
    if ((e = getenv("OMV_HOST")) && *e) snprintf(g_host, sizeof(g_host), "%s", e);
    if ((e = getenv("OMV_API_KEY")) && *e) snprintf(g_api_key, sizeof(g_api_key), "%s", e);
    if ((e = getenv("OMV_CORS_ORIGIN")) && *e) snprintf(g_cors, sizeof(g_cors), "%s", e);
    if ((e = getenv("OMV_RATE_LIMIT")) && *e) g_rate_limit = atoi(e);
    if ((e = getenv("OMV_ALLOW_PROXY")) && !strcmp(e, "1")) g_allow_proxy = 1;
    if ((e = getenv("OMV_PROXY_ALLOWLIST")) && *e) snprintf(g_proxy_allow, sizeof(g_proxy_allow), "%s", e);
    if (!realpath((e = getenv("OMV_PUBLIC_DIR")) && *e ? e : ".", g_pub_dir)) {
        if (!realpath(".", g_pub_dir)) snprintf(g_pub_dir, sizeof(g_pub_dir), ".");
    }
    if (!realpath((e = getenv("OMV_FILES_DIR")) && *e ? e : ".", g_files_dir)) {
        if (!realpath(".", g_files_dir)) snprintf(g_files_dir, sizeof(g_files_dir), ".");
    }

    int lfd = socket(AF_INET, SOCK_STREAM, 0); if (lfd < 0) { perror("socket"); return 1; }
    int yes = 1; setsockopt(lfd, SOL_SOCKET, SO_REUSEADDR, &yes, sizeof(yes));
    struct sockaddr_in addr; memset(&addr, 0, sizeof(addr));
    addr.sin_family = AF_INET; addr.sin_port = htons((uint16_t)g_port);
    if (!strcmp(g_host, "0.0.0.0") || !strcmp(g_host, "*")) addr.sin_addr.s_addr = htonl(INADDR_ANY); else if (inet_pton(AF_INET, g_host, &addr.sin_addr) <= 0) { fprintf(stderr, "invalid OMV_HOST\n"); close(lfd); return 1; }
    if (bind(lfd, (struct sockaddr *)&addr, sizeof(addr)) < 0 || listen(lfd, 64) < 0) { perror("bind/listen"); close(lfd); return 1; }
    printf("{\"event\":\"server_start\",\"engine\":\"ompivec-c11\",\"host\":\"%s\",\"port\":%d,\"proxy\":%s}\n", g_host, g_port, g_allow_proxy ? "true" : "false"); fflush(stdout);

    while (g_running) {
        fd_set fds; FD_ZERO(&fds); FD_SET(lfd, &fds);
        struct timeval tv = {0, 500000};
        if (select(lfd + 1, &fds, NULL, NULL, &tv) <= 0) continue;
        struct sockaddr_in cli; socklen_t cl = sizeof(cli);
        int cfd = accept(lfd, (struct sockaddr *)&cli, &cl); if (cfd < 0) continue;
        pthread_mutex_lock(&g_stat_mtx);
        if (g_active_conns >= MAX_WS_CLIENTS) { pthread_mutex_unlock(&g_stat_mtx); close(cfd); continue; }
        g_active_conns++; pthread_mutex_unlock(&g_stat_mtx);
        conn_arg_t *ca = (conn_arg_t *)malloc(sizeof(conn_arg_t));
        if (!ca) { close(cfd); pthread_mutex_lock(&g_stat_mtx); g_active_conns--; pthread_mutex_unlock(&g_stat_mtx); continue; }
        ca->fd = cfd; inet_ntop(AF_INET, &cli.sin_addr, ca->ip, sizeof(ca->ip));
        pthread_t th; if (pthread_create(&th, NULL, client_thread, ca) == 0) pthread_detach(th);
        else { free(ca); close(cfd); pthread_mutex_lock(&g_stat_mtx); g_active_conns--; pthread_mutex_unlock(&g_stat_mtx); }
    }
    close(lfd); printf("{\"event\":\"server_stop\"}\n"); fflush(stdout); return 0;
}
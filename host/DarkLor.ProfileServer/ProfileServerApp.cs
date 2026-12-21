using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DarkLor.Core.Catalog;
using DarkLor.Core.Profiles;

namespace DarkLor.ProfileServer;

public static class ProfileServerApp
{
    private static readonly JsonSerializerOptions SnakeJson = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    public static WebApplication Build(ProfileServerOptions options, string[]? args = null)
    {
        var builder = WebApplication.CreateBuilder(args ?? []);
        builder.WebHost.UseUrls(options.BindUrl);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        var store = new ProfileStoreService(options);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(options);

        var app = builder.Build();

        // Constant-time authentication:
        // - /v1/health, /, /admin: public shell (admin page contains zero secrets; API calls carry token).
        // - /v1/admin/*: requires AdminToken (falls back to BearerToken when AdminToken is unset).
        // - /v1/*: requires BearerToken.
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            if (path.Equals("/v1/health", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/admin", StringComparison.OrdinalIgnoreCase))
            {
                await next();
                return;
            }

            bool isAdminRoute = path.StartsWithSegments("/v1/admin", StringComparison.OrdinalIgnoreCase);
            var expectedToken = isAdminRoute
                ? (!string.IsNullOrEmpty(options.AdminToken) ? options.AdminToken : options.BearerToken)
                : options.BearerToken;

            if (!string.IsNullOrEmpty(expectedToken))
            {
                var suppliedToken = ExtractToken(ctx.Request, allowAdminHeader: isAdminRoute);
                if (suppliedToken == null)
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsJsonAsync(new { ok = false, error = isAdminRoute ? "missing admin token" : "missing bearer token" });
                    return;
                }
                var supplied = Encoding.UTF8.GetBytes(suppliedToken);
                var expected = Encoding.UTF8.GetBytes(expectedToken.Trim());
                if (supplied.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(supplied, expected))
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsJsonAsync(new { ok = false, error = isAdminRoute ? "invalid admin token" : "invalid bearer token" });
                    return;
                }
            }
            await next();
        });

        app.MapGet("/", () => Results.Redirect("/admin"));
        app.MapGet("/admin", () => Results.Content(AdminConsoleHtml, "text/html; charset=utf-8"));

        app.MapGet("/v1/health", (ProfileStoreService svc) =>
        {
            var m = svc.GetCatalogManifest();
            var kbConfigured = !string.IsNullOrWhiteSpace(svc.ResolvedKeyboxPath) && File.Exists(svc.ResolvedKeyboxPath);
            return Results.Json(new
            {
                ok = true,
                service = "DarkLor.ProfileServer",
                audited_profiles = m.Count,
                manifest_sha256 = m.Sha256,
                keybox_configured = kbConfigured,
            }, SnakeJson);
        });

        app.MapGet("/v1/catalog/profiles", (HttpResponse resp, ProfileStoreService svc) =>
        {
            var manifest = svc.GetCatalogManifest();
            resp.Headers["X-DarkLor-Manifest-Sha256"] = manifest.Sha256;
            return Results.Json(manifest, SnakeJson);
        });

        app.MapGet("/v1/pif/latest", async (HttpRequest req, HttpResponse resp, ProfileStoreService svc, CancellationToken ct) =>
        {
            bool force = req.Query.TryGetValue("refresh", out var r) && (r == "1" || r.ToString().Equals("true", StringComparison.OrdinalIgnoreCase));
            string? device = req.Query.TryGetValue("device", out var d) ? d.ToString().Trim() : null;
            var (ok, pifJson, sha256, err) = await svc.GetLatestPifAsync(force, device, ct);
            if (!ok)
                return Results.Json(new { ok = false, error = err }, SnakeJson, statusCode: 503);
            resp.Headers["X-DarkLor-Manifest-Sha256"] = sha256;
            return Results.Content(pifJson, "application/json", Encoding.UTF8);
        });

        app.MapGet("/v1/pif/pool", (HttpResponse resp, ProfileStoreService svc) =>
        {
            var (ok, poolJson, sha256, err) = svc.GetPifPool();
            if (!ok)
                return Results.Json(new { ok = false, error = err }, SnakeJson, statusCode: 404);
            resp.Headers["X-DarkLor-Manifest-Sha256"] = sha256;
            return Results.Content(poolJson, "application/json", Encoding.UTF8);
        });

        // Metadata-only keybox status for client tools & health checks (never returns XML).
        app.MapGet("/v1/keybox/status", async (HttpRequest req, HttpResponse resp, ProfileStoreService svc, CancellationToken ct) =>
        {
            resp.Headers["Cache-Control"] = "no-store";
            bool? checkCrl = ParseCheckCrlQuery(req);
            var status = await svc.GetActiveKeyboxStatusAsync(checkCrl, ct);
            return Results.Json(status, SnakeJson);
        });

        // Authenticated in-memory keybox delivery for DarkLorChanger clients (never cached on client disk).
        app.MapGet("/v1/keybox/active", async (HttpResponse resp, ProfileStoreService svc, CancellationToken ct) =>
        {
            resp.Headers["Cache-Control"] = "no-store";
            resp.Headers["Pragma"] = "no-cache";
            var kb = await svc.GetActiveKeyboxAsync(ct);
            if (kb == null)
                return Results.Json(new { present = false, error = "no eligible active keybox configured on host" }, SnakeJson, statusCode: 404);
            resp.Headers["X-DarkLor-Manifest-Sha256"] = kb.Sha256;
            return Results.Json(kb, SnakeJson);
        });

        // Admin Keybox management endpoints (host-side only).
        app.MapGet("/v1/admin/keybox/status", async (HttpRequest req, HttpResponse resp, ProfileStoreService svc, CancellationToken ct) =>
        {
            resp.Headers["Cache-Control"] = "no-store";
            bool? checkCrl = ParseCheckCrlQuery(req);
            var status = await svc.GetActiveKeyboxStatusAsync(checkCrl, ct);
            return Results.Json(status, SnakeJson);
        });

        async Task<IResult> HandleAdminKeyboxUpload(HttpRequest req, HttpResponse resp, ProfileStoreService svc, CancellationToken ct)
        {
            resp.Headers["Cache-Control"] = "no-store";
            var xml = await ReadKeyboxXmlFromRequestAsync(req, ct);
            if (string.IsNullOrWhiteSpace(xml))
                return Results.Json(new { ok = false, error = "empty keybox payload" }, SnakeJson, statusCode: 400);

            bool? checkCrl = ParseCheckCrlQuery(req);
            var (accepted, statusCode, status, err) = await svc.SetActiveKeyboxAsync(xml, checkCrl, ct);
            if (!string.IsNullOrEmpty(status.Sha256))
                resp.Headers["X-DarkLor-Manifest-Sha256"] = status.Sha256;
            return Results.Json(new { ok = accepted, error = err, keybox = status }, SnakeJson, statusCode: statusCode);
        }

        app.MapPost("/v1/admin/keybox", HandleAdminKeyboxUpload);
        app.MapPut("/v1/admin/keybox", HandleAdminKeyboxUpload);

        app.MapDelete("/v1/admin/keybox", async (HttpResponse resp, ProfileStoreService svc, CancellationToken ct) =>
        {
            resp.Headers["Cache-Control"] = "no-store";
            var (deleted, message) = await svc.DeleteActiveKeyboxAsync(ct);
            return Results.Json(new { ok = true, deleted, message }, SnakeJson);
        });

        app.MapPost("/v1/ingest/dump", async (HttpRequest req, HttpResponse resp, ProfileStoreService svc, CancellationToken ct) =>
        {
            DeviceCatalogEntry? entry;
            try
            {
                entry = await JsonSerializer.DeserializeAsync<DeviceCatalogEntry>(req.Body, SnakeJson, ct);
            }
            catch (JsonException ex)
            {
                return Results.Json(new { ok = false, errors = new[] { $"invalid JSON: {ex.Message}" } }, SnakeJson, statusCode: 400);
            }
            if (entry == null)
                return Results.Json(new { ok = false, errors = new[] { "empty body" } }, SnakeJson, statusCode: 400);

            var (accepted, statusCode, message, errors, sha256) = svc.IngestDump(entry);
            if (!string.IsNullOrEmpty(sha256))
                resp.Headers["X-DarkLor-Manifest-Sha256"] = sha256;
            return Results.Json(new { ok = accepted, message, errors, manifest_sha256 = sha256 }, SnakeJson, statusCode: statusCode);
        });

        app.MapPost("/v1/validate", async (HttpRequest req, CancellationToken ct) =>
        {
            using var doc = await JsonDocument.ParseAsync(req.Body, cancellationToken: ct);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize<List<DeviceCatalogEntry>>(doc.RootElement.GetRawText(), SnakeJson) ?? [];
                var report = ProfileAuditGate.AuditCatalog(list);
                return Results.Json(report, SnakeJson, statusCode: report.Passed ? 200 : 422);
            }
            var single = JsonSerializer.Deserialize<DeviceCatalogEntry>(doc.RootElement.GetRawText(), SnakeJson);
            if (single == null)
                return Results.Json(new { passed = false, errors = new[] { "empty object" } }, SnakeJson, statusCode: 400);
            var errs = ProfileAuditGate.AuditEntry(single);
            return Results.Json(new { passed = errs.Count == 0, errors = errs }, SnakeJson, statusCode: errs.Count == 0 ? 200 : 422);
        });

        return app;
    }

    private static string? ExtractToken(HttpRequest req, bool allowAdminHeader)
    {
        var auth = req.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (auth.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return auth[prefix.Length..].Trim();
        if (allowAdminHeader && req.Headers.TryGetValue("X-Admin-Token", out var hdr) && !string.IsNullOrWhiteSpace(hdr))
            return hdr.ToString().Trim();
        return null;
    }

    private static bool? ParseCheckCrlQuery(HttpRequest req)
    {
        if (!req.Query.TryGetValue("check_crl", out var val)) return null;
        var s = val.ToString().Trim();
        if (s is "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        if (s is "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        return null;
    }

    private static async Task<string?> ReadKeyboxXmlFromRequestAsync(HttpRequest req, CancellationToken ct)
    {
        if (req.HasFormContentType)
        {
            var form = await req.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.GetFile("keybox") ?? form.Files.FirstOrDefault();
            if (file != null && file.Length > 0 && file.Length <= 512 * 1024)
            {
                using var sr = new StreamReader(file.OpenReadStream(), Encoding.UTF8);
                return await sr.ReadToEndAsync(ct);
            }
            if (form.TryGetValue("xml", out var xmlField) && !string.IsNullOrWhiteSpace(xmlField))
                return xmlField.ToString();
            return null;
        }

        using var reader = new StreamReader(req.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.TryGetProperty("xml", out var xmlEl) && xmlEl.ValueKind == JsonValueKind.String)
                    return xmlEl.GetString();
            }
            catch (JsonException)
            {
                return null;
            }
        }
        return trimmed;
    }

    private const string AdminConsoleHtml = """
<!doctype html>
<html lang="vi">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>DarkLor Keybox &amp; Profile Host</title>
<style>
  :root { --bg:#f5f7fb; --card:#fff; --border:#dde3ee; --text:#18202c; --muted:#5c687a; --blue:#1d4ed8; --green:#15803d; --red:#b91c1c; --amber:#b45309; }
  * { box-sizing:border-box; }
  body { margin:0; font:14px/1.5 "Segoe UI",system-ui,sans-serif; background:var(--bg); color:var(--text); }
  .wrap { max-width:860px; margin:28px auto; padding:0 16px; }
  h1 { margin:0 0 4px; font-size:21px; }
  .sub { color:var(--muted); margin:0 0 20px; }
  .card { background:var(--card); border:1px solid var(--border); border-radius:10px; padding:18px 20px; margin-bottom:16px; box-shadow:0 1px 2px rgba(15,23,42,.04); }
  .row { display:flex; gap:10px; align-items:center; flex-wrap:wrap; }
  label { font-weight:600; display:block; margin-bottom:6px; }
  input[type=text], input[type=password], textarea { width:100%; border:1px solid var(--border); border-radius:6px; padding:8px 10px; font:13px "Consolas",monospace; background:#fafcff; }
  textarea { min-height:140px; resize:vertical; }
  button { border:1px solid var(--border); background:#fff; color:var(--text); border-radius:6px; padding:8px 14px; font-weight:600; cursor:pointer; }
  button.primary { background:var(--blue); color:#fff; border-color:var(--blue); }
  button.danger { background:#fff; color:var(--red); border-color:#fecaca; }
  button:disabled { opacity:.55; cursor:wait; }
  .badge { display:inline-block; padding:2px 9px; border-radius:999px; font-size:12px; font-weight:700; }
  .ok { background:#dcfce7; color:var(--green); }
  .bad { background:#fee2e2; color:var(--red); }
  .warn { background:#fef3c7; color:var(--amber); }
  .kv { display:grid; grid-template-columns:160px 1fr; gap:6px 12px; font-size:13px; margin-top:12px; }
  .kv div:nth-child(odd) { color:var(--muted); }
  .mono { font-family:"Consolas",monospace; word-break:break-all; }
  #msg { margin-top:12px; font-weight:600; }
</style>
</head>
<body>
<div class="wrap">
  <h1>DarkLor Keybox &amp; Profile Host</h1>
  <p class="sub">Quản lý Keybox tập trung phía Host. DarkLorChanger kéo Keybox trực tiếp qua RAM khi Change — không lưu file keybox.xml ở máy người dùng.</p>

  <div class="card">
    <div class="row" style="justify-content:space-between">
      <div><strong>Trạng thái Keybox đang cấp cho Tool</strong> <span id="badge" class="badge warn">Đang tải...</span></div>
      <div class="row">
        <button id="btnRefresh" onclick="loadStatus(true)">Kiểm tra lại CRL</button>
        <button class="danger" onclick="deleteKeybox()">Xóa Keybox</button>
      </div>
    </div>
    <div id="kv" class="kv"></div>
  </div>

  <div class="card">
    <label for="token">Admin Token (nếu Host bật xác thực)</label>
    <input id="token" type="password" placeholder="Để trống nếu Host không yêu cầu token" onchange="sessionStorage.setItem('dl_adm',this.value)">
  </div>

  <div class="card">
    <label>Thêm / Thay Keybox mới (.xml) lên Host</label>
    <div class="row" style="margin-bottom:10px">
      <input id="fileInput" type="file" accept=".xml,text/xml,application/xml">
      <label style="display:flex;align-items:center;gap:6px;margin:0;font-weight:400"><input id="chkCrl" type="checkbox" checked> Kiểm tra Google CRL trước khi lưu</label>
    </div>
    <textarea id="xmlBox" placeholder="Hoặc dán trực tiếp nội dung <AndroidAttestation>...</AndroidAttestation> vào đây"></textarea>
    <div class="row" style="margin-top:12px">
      <button id="btnUpload" class="primary" onclick="uploadKeybox()">Kiểm định &amp; Lưu Keybox lên Host</button>
    </div>
    <div id="msg"></div>
  </div>

  <div class="card">
    <label>Cấu hình phía Tool người dùng (appsettings.local.json)</label>
    <pre id="cfgSnippet" class="mono" style="margin:6px 0 0;background:#f8fafc;padding:10px;border-radius:6px;border:1px solid var(--border)"></pre>
  </div>
</div>
<script>
const $ = id => document.getElementById(id);
$('token').value = sessionStorage.getItem('dl_adm') || '';
$('cfgSnippet').textContent = JSON.stringify({ ProfileServer: { Url: location.origin, Token: "<client_bearer_token>" } }, null, 2);
$('fileInput').addEventListener('change', async e => {
  const f = e.target.files[0];
  if (f) $('xmlBox').value = await f.text();
});
function headers() {
  const t = $('token').value.trim();
  return t ? { 'Authorization': 'Bearer ' + t } : {};
}
async function loadStatus(checkCrl) {
  const b = $('badge'); b.className = 'badge warn'; b.textContent = 'Đang kiểm tra...';
  try {
    const r = await fetch('/v1/admin/keybox/status?check_crl=' + (checkCrl ? '1' : '0'), { headers: headers() });
    if (r.status === 401) { b.className = 'badge bad'; b.textContent = '401 — Nhập Admin Token'; $('kv').innerHTML = ''; return; }
    const d = await r.json();
    renderStatus(d);
  } catch (e) {
    b.className = 'badge bad'; b.textContent = 'Lỗi kết nối';
  }
}
function renderStatus(d) {
  const b = $('badge');
  if (!d.present) { b.className = 'badge warn'; b.textContent = 'Chưa có Keybox'; }
  else if (d.eligible && !d.any_revoked) { b.className = 'badge ok'; b.textContent = 'Sẵn sàng (' + (d.verdict || 'VALID') + ')'; }
  else { b.className = 'badge bad'; b.textContent = 'Không đạt (' + (d.verdict || 'INVALID') + ')'; }
  const rows = [
    ['Trạng thái', d.summary || '—'],
    ['SHA-256', d.sha256 || '—'],
    ['RKP / BootState', d.is_rkp ? ((d.rkp_status || 'RKP') + ' · ' + (d.boot_state || '—')) : 'Non-RKP'],
    ['Leaf CA:TRUE', d.present ? (d.leaf_is_ca ? 'Có' : 'KHÔNG (lỗi chuỗi)') : '—'],
    ['Google CRL', d.revocation_checked ? (d.any_revoked ? 'ĐÃ BỊ THU HỒI' : 'Sạch (chưa thu hồi)') : 'Chưa kiểm tra online'],
    ['Hết hạn (UTC)', d.earliest_not_after_utc || '—'],
    ['Cập nhật lúc', d.updated_utc || '—'],
  ];
  $('kv').innerHTML = rows.map(([k,v]) => `<div>${k}</div><div class="mono">${String(v).replace(/</g,'&lt;')}</div>`).join('');
}
async function uploadKeybox() {
  const xml = $('xmlBox').value.trim();
  if (!xml) { $('msg').style.color = 'var(--red)'; $('msg').textContent = 'Chưa chọn file hoặc dán nội dung XML.'; return; }
  $('btnUpload').disabled = true;
  $('msg').style.color = 'var(--muted)'; $('msg').textContent = 'Đang kiểm định X.509 / RKP / Google CRL...';
  try {
    const r = await fetch('/v1/admin/keybox?check_crl=' + ($('chkCrl').checked ? '1' : '0'), {
      method: 'POST',
      headers: { ...headers(), 'Content-Type': 'application/xml' },
      body: xml
    });
    const d = await r.json();
    if (r.ok && d.ok) {
      $('msg').style.color = 'var(--green)';
      $('msg').textContent = 'Đã lưu Keybox lên Host thành công! Tool người dùng sẽ tự kéo khi Change.';
      if (d.keybox) renderStatus(d.keybox);
      $('xmlBox').value = ''; $('fileInput').value = '';
    } else {
      $('msg').style.color = 'var(--red)';
      $('msg').textContent = 'Từ chối (' + r.status + '): ' + (d.error || 'Keybox không hợp lệ');
      if (d.keybox) renderStatus(d.keybox);
    }
  } catch (e) {
    $('msg').style.color = 'var(--red)'; $('msg').textContent = 'Lỗi: ' + e.message;
  } finally { $('btnUpload').disabled = false; }
}
async function deleteKeybox() {
  if (!confirm('Xóa Keybox đang hoạt động trên Host?')) return;
  const r = await fetch('/v1/admin/keybox', { method: 'DELETE', headers: headers() });
  const d = await r.json();
  $('msg').style.color = r.ok ? 'var(--green)' : 'var(--red)';
  $('msg').textContent = d.message || d.error || ('HTTP ' + r.status);
  loadStatus(false);
}
loadStatus(false);
</script>
</body>
</html>
""";
}

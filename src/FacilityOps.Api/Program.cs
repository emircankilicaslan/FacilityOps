using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using FacilityOps.Api.Data;
using FacilityOps.Api.Domain;
using FacilityOps.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// Veritabanı sağlayıcısı: Sqlite (varsayılan; geliştirme ve testler) veya SqlServer (üretim önerisi).
// Her sağlayıcının migration kümesi ayrıdır (bkz. SqlServerDbContext); servisler her iki durumda AppDbContext kullanır.
var saglayici = builder.Configuration.GetValue("Database:Provider", "Sqlite");
var baglanti = builder.Configuration.GetConnectionString("Default");
if (string.Equals(saglayici, "SqlServer", StringComparison.OrdinalIgnoreCase))
{
    if (string.IsNullOrWhiteSpace(baglanti))
        throw new InvalidOperationException("Database:Provider=SqlServer iken ConnectionStrings:Default ayarlanmalı. Ortam değişkeni: ConnectionStrings__Default");
    builder.Services.AddDbContext<AppDbContext, SqlServerDbContext>(o => o.UseSqlServer(baglanti));
}
else if (string.Equals(saglayici, "Sqlite", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(baglanti ?? "Data Source=facilityops.db"));
}
else
{
    throw new InvalidOperationException($"Bilinmeyen Database:Provider değeri: '{saglayici}' (Sqlite veya SqlServer olmalı).");
}
builder.Services.AddScoped<ArizaService>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<KullaniciService>();
builder.Services.AddScoped<DenetimService>();
builder.Services.AddHostedService<YenilemeTokeniTemizlikServisi>();
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("veritabani");

var jwtAnahtar = builder.Configuration["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtAnahtar) || jwtAnahtar.Length < 32)
    throw new InvalidOperationException("Jwt:Key ayarlanmalı (en az 32 karakter). Ortam değişkeni: Jwt__Key");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o => o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidateAudience = true,
        ValidAudience = builder.Configuration["Jwt:Audience"],
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtAnahtar)),
        ClockSkew = TimeSpan.FromMinutes(1)
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("YoneticiPolitikasi", p => p.RequireRole(Roller.Yonetici));

// Kaba kuvvet denemelerine karşı: kayıt/giriş uçlarında IP başına dakikada sınırlı istek.
var girisLimiti = builder.Configuration.GetValue("RateLimit:GirisDakika", 10);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("giris", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "bilinmeyen",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = girisLimiti, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
        Description = "/auth/giris ile alınan token"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = []
    });
});

var app = builder.Build();

// Ters vekil (nginx/ingress) arkasında gerçek istemci IP'si için. Varsayılan kapalı: başlık istemci tarafından sahtelenebileceğinden
// yalnızca uygulamanın doğrudan erişilemediği (sadece vekilin eriştiği) dağıtımlarda açılmalıdır.
if (app.Configuration.GetValue("Proxy:GuvenilirBaslik", false))
{
    var vekil = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
    };
    vekil.KnownNetworks.Clear();
    vekil.KnownProxies.Clear();
    app.UseForwardedHeaders(vekil);
}

using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();

// Canlı demo: Demo:Sifre verilmişse boş veritabanına kurgusal veri yüklenir.
await DemoVerisi.YukleAsync(app);

// Güvenlik başlıkları
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    // Arayüz yalnızca kendi kaynaklarını yükler. Swagger UI satır içi betik kullandığı için kapsam dışı.
    if (!ctx.Request.Path.StartsWithSegments("/swagger"))
        ctx.Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    await next();
});

// Hataları RFC 7807 (ProblemDetails) biçiminde ve uygun HTTP koduyla döndür; beklenmeyen hatalar loglanır, ayrıntı sızdırılmaz.
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (KeyNotFoundException e) { await Hata(ctx, 404, "Bulunamadı", e.Message); }
    catch (YetkiYokException e) { await Hata(ctx, 403, "Yetki yok", e.Message); }
    catch (UnauthorizedAccessException e) { await Hata(ctx, 401, "Yetkisiz", e.Message); }
    catch (ArgumentException e) { await Hata(ctx, 400, "Geçersiz istek", e.Message); }
    catch (InvalidOperationException e) { await Hata(ctx, 409, "Çakışma", e.Message); }
    // Gövde okunamadı/bozuk JSON (ör. geçersiz enum değeri): istemci hatasıdır, 500 değil 400 dönülür; ayrıntı sızdırılmaz.
    catch (BadHttpRequestException e) { await Hata(ctx, e.StatusCode, "Geçersiz istek", "İstek gövdesi okunamadı veya geçersiz."); }
    catch (Exception e)
    {
        ctx.RequestServices.GetRequiredService<ILogger<Program>>().LogError(e, "Beklenmeyen hata: {Yol}", ctx.Request.Path);
        await Hata(ctx, 500, "Sunucu hatası", "Beklenmeyen bir hata oluştu.");
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseSwagger();
app.UseSwaggerUI();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthChecks("/saglik");

app.MapPost("/auth/kayit", async (KayitIstegi istek, AuthService s) =>
{
    var k = await s.KayitAsync(istek);
    return Results.Created($"/auth/kayit/{k.Id}", new { k.Id, k.KullaniciAdi, k.Rol });
}).RequireRateLimiting("giris");

static object TokenYaniti(TokenCifti c) => new { token = c.Token, yenilemeTokeni = c.YenilemeTokeni, sonKullanma = c.TokenSonKullanma };

app.MapPost("/auth/giris", async (GirisIstegi istek, AuthService s) => TokenYaniti(await s.GirisAsync(istek)))
    .RequireRateLimiting("giris");

app.MapPost("/auth/yenile", async (YenilemeIstegi istek, AuthService s) => TokenYaniti(await s.YenileAsync(istek.YenilemeTokeni)))
    .RequireRateLimiting("giris");

app.MapPost("/auth/cikis", async (YenilemeIstegi istek, AuthService s) =>
{
    await s.CikisAsync(istek.YenilemeTokeni);
    return Results.NoContent();
}).RequireRateLimiting("giris");

var korumali = app.MapGroup("").RequireAuthorization();

korumali.MapPost("/auth/sifre-degistir", async (SifreDegistirIstegi istek, AuthService s, ClaimsPrincipal u) =>
{
    await s.SifreDegistirAsync(KullaniciId(u), istek.MevcutSifre, istek.YeniSifre);
    return Results.NoContent();
});

var yonetim = korumali.MapGroup("/kullanicilar").RequireAuthorization("YoneticiPolitikasi");
yonetim.MapGet("", (KullaniciService s) => s.ListeleAsync());
yonetim.MapPut("/{id:int}/rol", (int id, RolDegistirIstegi istek, KullaniciService s, ClaimsPrincipal u) =>
    s.RolDegistirAsync(id, istek.Rol, u.Identity?.Name ?? ""));
yonetim.MapPut("/{id:int}/durum", (int id, DurumDegistirIstegi istek, KullaniciService s, ClaimsPrincipal u) =>
    s.DurumDegistirAsync(id, istek.Aktif, u.Identity?.Name ?? ""));

// Denetim kaydı (kim, ne zaman, ne yaptı): yalnızca Yönetici.
var denetim = korumali.MapGroup("/denetim").RequireAuthorization("YoneticiPolitikasi");
denetim.MapGet("", (string? kullanici, string? islem, DateTime? baslangic, DateTime? bitis, int? sayfa, int? boyut, DenetimService s) =>
    s.ListeleAsync(kullanici, islem, baslangic, bitis, sayfa ?? 1, boyut ?? 25));
denetim.MapGet("/disa-aktar.xlsx", async (string? kullanici, string? islem, DateTime? baslangic, DateTime? bitis, DenetimService s) =>
    Results.File(await s.XlsxAsync(kullanici, islem, baslangic, bitis), Xlsx.ContentType, "denetim-kaydi.xlsx"));

korumali.MapPost("/istasyonlar", async (IstasyonOlustur istek, AppDbContext db, ClaimsPrincipal u) =>
{
    if (string.IsNullOrWhiteSpace(istek.Ad) || string.IsNullOrWhiteSpace(istek.Sehir))
        throw new ArgumentException("Ad ve şehir zorunludur.");
    if (istek.Ad.Length > 100 || istek.Sehir.Length > 50)
        throw new ArgumentException("Ad en fazla 100, şehir en fazla 50 karakter olabilir.");
    var i = new Istasyon { Ad = istek.Ad.Trim(), Sehir = istek.Sehir.Trim() };
    db.Istasyonlar.Add(i);
    Denetim.Ekle(db, u.Identity?.Name, u.FindFirstValue(ClaimTypes.Role), "IstasyonOlusturuldu", "Istasyon", null, $"{i.Ad} · {i.Sehir}");
    await db.SaveChangesAsync();
    return Results.Created($"/istasyonlar/{i.Id}", i);
}).RequireAuthorization("YoneticiPolitikasi");

korumali.MapGet("/istasyonlar", (AppDbContext db) => db.Istasyonlar.AsNoTracking().OrderBy(i => i.Ad).ToListAsync());

korumali.MapPost("/arizalar", async (ArizaOlustur istek, ArizaService s, ClaimsPrincipal u) =>
{
    var a = await s.OlusturAsync(istek, u.Identity?.Name ?? "");
    return Results.Created($"/arizalar/{a.Id}", a);
});

korumali.MapGet("/arizalar", (ArizaDurumu? durum, Oncelik? oncelik, bool? gecikmis, int? sayfa, int? boyut, string? atanan, string? ara, ArizaService s) =>
    s.ListeleAsync(durum, oncelik, gecikmis, sayfa ?? 1, boyut ?? 20, atanan, ara));

korumali.MapGet("/arizalar/ozet", (ArizaService s) => s.OzetAsync());
korumali.MapGet("/arizalar/{id:int}/gecmis", (int id, ArizaService s) => s.GecmisAsync(id));
korumali.MapGet("/arizalar/{id:int}", (int id, ArizaService s) => s.DetayAsync(id));

korumali.MapGet("/arizalar/disa-aktar", async (ArizaDurumu? durum, Oncelik? oncelik, bool? gecikmis, ArizaService s) =>
        Results.File(await s.CsvAsync(durum, oncelik, gecikmis), "text/csv; charset=utf-8", "arizalar.csv"))
    .RequireAuthorization("YoneticiPolitikasi");

korumali.MapGet("/arizalar/disa-aktar.xlsx", async (ArizaDurumu? durum, Oncelik? oncelik, bool? gecikmis, ArizaService s) =>
        Results.File(await s.XlsxAsync(durum, oncelik, gecikmis), Xlsx.ContentType, "arizalar.xlsx"))
    .RequireAuthorization("YoneticiPolitikasi");

korumali.MapPost("/arizalar/{id:int}/ata", (int id, ArizaAta istek, ArizaService s, ClaimsPrincipal u) =>
        s.AtaAsync(id, istek.Kisi, u.Identity?.Name ?? ""))
    .RequireAuthorization("YoneticiPolitikasi");
korumali.MapPost("/arizalar/{id:int}/coz", (int id, ArizaService s, ClaimsPrincipal u) =>
    s.CozAsync(id, u.Identity?.Name ?? "", u.IsInRole(Roller.Yonetici)));
korumali.MapPost("/arizalar/{id:int}/kapat", (int id, ArizaService s, ClaimsPrincipal u) =>
        s.KapatAsync(id, u.Identity?.Name ?? ""))
    .RequireAuthorization("YoneticiPolitikasi");

app.Run();

static int KullaniciId(ClaimsPrincipal u) =>
    int.TryParse(u.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id
        : throw new UnauthorizedAccessException("Kullanıcı kimliği okunamadı.");

static Task Hata(HttpContext ctx, int kod, string baslik, string detay)
{
    ctx.Response.StatusCode = kod;
    return ctx.Response.WriteAsJsonAsync(
        new ProblemDetails { Status = kod, Title = baslik, Detail = detay, Instance = ctx.Request.Path },
        options: null, contentType: "application/problem+json");
}

public partial class Program;

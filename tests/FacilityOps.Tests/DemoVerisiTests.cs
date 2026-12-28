using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FacilityOps.Tests;

public class DemoVerisiTests : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private readonly string _dbDosya = Path.Combine(Path.GetTempPath(), $"facilityops-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _factory;

    public DemoVerisiTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Default", $"Data Source={_dbDosya}");
            b.UseSetting("Jwt:Key", "test-icin-en-az-otuz-iki-karakterlik-anahtar-0123456789");
            b.UseSetting("Demo:Sifre", "demo-sifre-123");
            b.UseSetting("Demo:YoneticiSifre", "yonetici-sifre-123");
        });
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_dbDosya); } catch { /* geçici dosya */ }
    }

    [Fact]
    public async Task DemoAyariVarsa_VeriYuklenirVeZiyaretciYoneticiOlamaz()
    {
        var c = _factory.CreateClient();

        var kayit = await c.PostAsJsonAsync("/auth/kayit", new { kullaniciAdi = "ziyaretci", sifre = "sifre12345" });
        Assert.Equal(HttpStatusCode.Created, kayit.StatusCode);
        Assert.Contains("Personel", await kayit.Content.ReadAsStringAsync());

        var giris = await c.PostAsJsonAsync("/auth/giris", new { kullaniciAdi = "demo", sifre = "demo-sifre-123" });
        Assert.Equal(HttpStatusCode.OK, giris.StatusCode);
    }
}

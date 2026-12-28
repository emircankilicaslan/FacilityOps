using Microsoft.EntityFrameworkCore;
using FacilityOps.Api.Data;
using FacilityOps.Api.Domain;

namespace FacilityOps.Api.Services;

/// <summary>
/// Canlı demo için kurgusal başlangıç verisi. Yalnızca Demo:Sifre ve Demo:YoneticiSifre verilmişse ve hiç kullanıcı yoksa çalışır;
/// böylece boş açılan bir demoda ilk kayıt olan ziyaretçi yönetici olamaz.
/// </summary>
public static class DemoVerisi
{
    public static async Task YukleAsync(WebApplication app)
    {
        var sifre = app.Configuration["Demo:Sifre"];
        var yoneticiSifre = app.Configuration["Demo:YoneticiSifre"];
        if (string.IsNullOrWhiteSpace(sifre) || string.IsNullOrWhiteSpace(yoneticiSifre)) return;

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.Kullanicilar.AnyAsync()) return;

        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        var arizalar = scope.ServiceProvider.GetRequiredService<ArizaService>();
        await auth.KayitAsync(new KayitIstegi("yonetici", yoneticiSifre)); // ilk kayıt => Yönetici
        await auth.KayitAsync(new KayitIstegi("demo", sifre));

        var gar = new Istasyon { Ad = "Ankara Garı", Sehir = "Ankara" };
        var liman = new Istasyon { Ad = "Esenboğa Havalimanı", Sehir = "Ankara" };
        var trafo = new Istasyon { Ad = "Polatlı Trafo Merkezi", Sehir = "Polatlı" };
        db.Istasyonlar.AddRange(gar, liman, trafo);
        await db.SaveChangesAsync();

        Task<ArizaKaydi> Ac(Istasyon i, string baslik, string aciklama, Oncelik oncelik) =>
            arizalar.OlusturAsync(new ArizaOlustur(i.Id, baslik, aciklama, oncelik), "yonetici");

        var bant = await Ac(liman, "Bagaj bandı B hattı durdu", "Motor aşırı ısınma hatası veriyor.", Oncelik.Kritik);
        var peron = await Ac(gar, "Peron 3 aydınlatması yanmıyor", "Altı armatür arızalı.", Oncelik.Yuksek);
        var biletmatik = await Ac(gar, "Biletmatik ekranı donuyor", "Dokunmatik ekran yanıt vermiyor.", Oncelik.Normal);
        await Ac(trafo, "Trafo yağ seviyesi alarmı", "Seviye sensörü eşiğin altını gösteriyor.", Oncelik.Kritik);

        await arizalar.AtaAsync(bant.Id, "demo", "yonetici");
        await arizalar.AtaAsync(peron.Id, "Saha ekibi", "yonetici");
        await arizalar.AtaAsync(biletmatik.Id, "demo", "yonetici");
        await arizalar.CozAsync(biletmatik.Id, "demo", yonetici: false);
    }
}

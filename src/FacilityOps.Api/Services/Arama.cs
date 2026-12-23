using System.Linq.Expressions;
using System.Reflection;

namespace FacilityOps.Api.Services;

/// <summary>
/// Türkçe harflere duyarlı, büyük/küçük harf ayırmayan karşılaştırma.
/// SQLite'ın lower() işlevi yalnızca ASCII harfleri küçültür (Ç, Ğ, İ, Ö, Ş, Ü kalır); "I" ile "ı" da farklı harflerdir.
/// Bu yüzden iki taraf da (sütun SQL'de, aranan metin burada) önce aynı biçime getirilir:
/// Türkçe büyük harfler küçüğüne çevrilir, noktalı/noktasız i tek harf sayılır. Replace ve lower her iki sağlayıcıda çevrilir.
/// </summary>
public static class Arama
{
    private static readonly (string Kaynak, string Hedef)[] Esleme =
    [
        ("Ç", "ç"), ("Ğ", "ğ"), ("İ", "i"), ("Ö", "ö"), ("Ş", "ş"), ("Ü", "ü"), ("I", "i"), ("ı", "i"),
    ];

    private static readonly MethodInfo ReplaceYontemi =
        typeof(string).GetMethod(nameof(string.Replace), [typeof(string), typeof(string)])!;
    private static readonly MethodInfo KucukHarfYontemi = typeof(string).GetMethod(nameof(string.ToLower), Type.EmptyTypes)!;
    private static readonly MethodInfo IcerirYontemi = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;

    /// <summary>Aranan metni karşılaştırma biçimine getirir (başındaki/sonundaki boşluk atılır).</summary>
    public static string Katla(string metin)
    {
        var s = metin.Trim();
        foreach (var (kaynak, hedef) in Esleme) s = s.Replace(kaynak, hedef, StringComparison.Ordinal);
        return s.ToLowerInvariant();
    }

    private static Expression KatlaSutun(Expression sutun)
    {
        foreach (var (kaynak, hedef) in Esleme)
            sutun = Expression.Call(sutun, ReplaceYontemi, Expression.Constant(kaynak), Expression.Constant(hedef));
        return Expression.Call(sutun, KucukHarfYontemi);
    }

    /// <summary>Alan, aranan metni (büyük/küçük harf ve noktalı/noktasız i ayırmadan) içeriyor mu?</summary>
    public static Expression<Func<T, bool>> Icerir<T>(Expression<Func<T, string?>> alan, string aranan) =>
        Expression.Lambda<Func<T, bool>>(
            Expression.Call(KatlaSutun(alan.Body), IcerirYontemi, Expression.Constant(Katla(aranan))), alan.Parameters);

    /// <summary>Alan, verilen metne (büyük/küçük harf ve noktalı/noktasız i ayırmadan) eşit mi? Alan null ise false.</summary>
    public static Expression<Func<T, bool>> Esit<T>(Expression<Func<T, string?>> alan, string aranan) =>
        Expression.Lambda<Func<T, bool>>(
            Expression.Equal(KatlaSutun(alan.Body), Expression.Constant(Katla(aranan), typeof(string))), alan.Parameters);
}

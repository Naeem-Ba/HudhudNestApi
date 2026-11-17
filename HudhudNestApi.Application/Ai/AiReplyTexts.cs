using System.Globalization;

namespace HudhudNestApi.Application.Ai;

/// <summary>
/// The assistant's sentences in the four platform languages. Phase 0 answers are written by the server from these
/// templates (no model), so they can only say what the search actually returned.
/// </summary>
internal static class AiReplyTexts
{
    public static string Results(string lang, int total, int shown) => lang switch
    {
        "de" => total <= shown ? $"Ich habe {total} passende Angebote gefunden:" : $"Ich habe {Num(total, lang)} passende Angebote gefunden. Hier sind die ersten {shown}:",
        "en" => total <= shown ? $"I found {total} matching listing{(total == 1 ? "" : "s")}:" : $"I found {Num(total, lang)} matching listings. Here are the first {shown}:",
        "tr" => total <= shown ? $"{total} uygun ilan buldum:" : $"{Num(total, lang)} uygun ilan buldum. İşte ilk {shown} tanesi:",
        _ => total <= shown ? $"وجدت {total} {(total == 1 ? "إعلانًا مطابقًا" : "إعلانات مطابقة")}:" : $"وجدت {Num(total, lang)} إعلانًا مطابقًا. هذه أول {shown}:"
    };

    public static string NoResults(string lang) => lang switch
    {
        "de" => "Im Moment gibt es kein Angebot, das alle diese Wünsche erfüllt. Versuchen Sie einen höheren Preis oder eine größere Gegend, oder speichern Sie die Suche, um benachrichtigt zu werden.",
        "en" => "There is no listing that matches all of this right now. Try a higher price or a wider area, or save the search to be notified.",
        "tr" => "Şu anda tüm bu koşullara uyan bir ilan yok. Fiyatı veya bölgeyi genişletmeyi deneyin ya da bildirim almak için aramayı kaydedin.",
        _ => "لا توجد حاليًا إعلانات تطابق كل هذه الشروط. جرّب رفع السعر أو توسيع المنطقة، أو احفظ البحث ليصلك إشعار."
    };

    public static string CurrencyGuess(string lang, string currency) => lang switch
    {
        "de" => $"Da keine Währung genannt wurde, habe ich {currency} angenommen. Sie können das ändern.",
        "en" => $"You did not name a currency, so I assumed {currency}. You can change it.",
        "tr" => $"Para birimi belirtilmediği için {currency} varsaydım. Değiştirebilirsiniz.",
        _ => $"لم تذكر العملة فافترضت {CurrencyNameAr(currency)}. يمكنك تعديلها."
    };

    public static string PlaceAsText(string lang, string place) => lang switch
    {
        "de" => $"„{place}“ ist nicht in der Ortsliste, deshalb habe ich es als Text in den Anzeigen gesucht.",
        "en" => $"“{place}” is not in the list of places, so I searched for it as text in the listings.",
        "tr" => $"“{place}” yer listesinde yok, bu yüzden ilanlarda metin olarak aradım.",
        _ => $"«{place}» غير موجود في قائمة المناطق، فبحثت عنه كنص داخل الإعلانات."
    };

    public static string Clarify(string lang) => lang switch
    {
        "de" => "Ich habe nicht ganz verstanden, wonach Sie suchen. Schreiben Sie zum Beispiel: „3-Zimmer-Wohnung zur Miete in Damaskus bis 300 Dollar“.",
        "en" => "I did not quite understand what you are looking for. Try for example: “3-bedroom apartment for rent in Damascus up to 300 dollars”.",
        "tr" => "Ne aradığınızı tam anlayamadım. Örneğin şöyle yazın: “Şam'da kiralık 3+1 daire, en fazla 300 dolar”.",
        _ => "لم أفهم تمامًا ما تبحث عنه. اكتب مثلًا: «شقة للإيجار في المزة، 3 غرف، حتى مليوني ليرة»."
    };

    public static string Help(string lang) => lang switch
    {
        "de" => "Ich bin Hudhud, der Suchassistent von HudhudNest. Beschreiben Sie in Ihren Worten, was Sie suchen: Miete oder Kauf, Gegend, Zimmer, Preis, Etage … und ich zeige Ihnen echte Angebote der Plattform.",
        "en" => "I am Hudhud, HudhudNest's search assistant. Describe what you are looking for in your own words: rent or buy, area, rooms, price, floor … and I will show you real listings from the platform.",
        "tr" => "Ben Hudhud, HudhudNest'in arama asistanıyım. Ne aradığınızı kendi kelimelerinizle yazın: kiralık veya satılık, bölge, oda sayısı, fiyat, kat … ve size platformdaki gerçek ilanları göstereyim.",
        _ => "أنا هدهد، مساعد البحث في HudhudNest. اكتب ما تبحث عنه بكلماتك: بيع أو إيجار، المنطقة، عدد الغرف، السعر، الطابق… وسأعرض لك إعلانات حقيقية من المنصة."
    };

    public static string Valuation(string lang) => lang switch
    {
        "de" => "Ich kann den Wert einer Immobilie nicht schätzen. Die Funktion „Preis schätzen“ der Plattform gibt Ihnen eine Spanne auf Grundlage ähnlicher Angebote.",
        "en" => "I cannot estimate what a property is worth. The platform's “Price estimate” tool gives you a range based on similar listings.",
        "tr" => "Bir mülkün değerini tahmin edemem. Platformdaki “Fiyat tahmini” aracı benzer ilanlara dayalı bir aralık verir.",
        _ => "لا أستطيع تقدير قيمة عقار. أداة «تقدير السعر» في المنصة تعطيك نطاقًا مبنيًا على إعلانات مشابهة."
    };

    public static string Comparison(string lang) => lang switch
    {
        "de" => "Hier ist der Vergleich. Alle Werte stammen aus den Anzeigen selbst; „—“ heißt: nicht angegeben.",
        "en" => "Here is the comparison. All values come from the listings themselves; “—” means not stated.",
        "tr" => "İşte karşılaştırma. Tüm değerler ilanların kendisinden alınmıştır; “—” belirtilmemiş demektir.",
        _ => "هذه المقارنة. كل القيم من الإعلانات نفسها، و«—» تعني غير مذكور."
    };

    public static string ComparisonUnavailable(string lang) => lang switch
    {
        "de" => "Zum Vergleichen wählen Sie 2 bis 4 veröffentlichte Angebote.",
        "en" => "To compare, choose 2 to 4 published listings.",
        "tr" => "Karşılaştırmak için 2 ile 4 arasında yayında olan ilan seçin.",
        _ => "للمقارنة اختر من 2 إلى 4 إعلانات منشورة."
    };

    public static IReadOnlyList<string> ResultSuggestions(string lang) => lang switch
    {
        "de" => ["günstigste zuerst", "mit Aufzug", "nicht im Erdgeschoss"],
        "en" => ["cheapest first", "with elevator", "not ground floor"],
        "tr" => ["en ucuz önce", "asansörlü", "zemin kat olmasın"],
        _ => ["الأرخص أولًا", "مع مصعد", "مو أرضي"]
    };

    public static IReadOnlyList<string> HelpSuggestions(string lang) => lang switch
    {
        "de" => ["Wohnung zur Miete in Damaskus", "Haus zum Kauf in Aleppo bis 50000 Dollar"],
        "en" => ["apartment for rent in Damascus", "apartment for sale in Aleppo under 50000 dollars"],
        "tr" => ["Şam'da kiralık daire", "Halep'te satılık daire en fazla 50000 dolar"],
        _ => ["شقة للإيجار في دمشق", "شقة للبيع في حلب حتى 50 ألف دولار"]
    };

    private static string Num(int value, string lang)
        => value.ToString("N0", CultureInfo.GetCultureInfo(lang switch { "de" => "de-DE", "tr" => "tr-TR", "en" => "en-US", _ => "en-US" }));

    private static string CurrencyNameAr(string code) => code switch
    {
        "USD" => "الدولار",
        "SYP" => "الليرة السورية",
        "EUR" => "اليورو",
        "TRY" => "الليرة التركية",
        _ => code
    };
}

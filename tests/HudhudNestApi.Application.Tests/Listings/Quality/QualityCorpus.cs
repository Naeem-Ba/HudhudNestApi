namespace HudhudNestApi.Application.Tests.Listings.Quality;

public enum Expected { Clean, Partial, Fallback }

/// <summary>One synthetic, hand-labelled sample. Category groups the samples in the report.</summary>
public sealed record CorpusSample(string Category, string Text, string Target, Expected Expected);

/// <summary>
/// Synthetic listing-like texts labelled BY HAND (by the author of the guardian, so this measures the rules against the author's
/// judgement, not against real ads). Real-ad numbers need the metrics of a Staging/Production run in log-only mode.
/// Expected.Fallback = a reader of the target language would meet text they cannot read as part of what is presented as their language.
/// </summary>
public static class QualityCorpus
{
    public static IReadOnlyList<CorpusSample> All { get; } = Build();

    private static List<CorpusSample> Build()
    {
        var s = new List<CorpusSample>();
        void Add(string cat, string target, Expected e, params string[] texts) { foreach (var t in texts) s.Add(new CorpusSample(cat, t, target, e)); }

        // A. Pure text in the reader's own language: must be Clean (false fallbacks here are the cost of being too strict).
        Add("A pure ar", "ar", Expected.Clean,
            "شقة مفروشة في المزة قرب الجامعة",
            "شقة واسعة ومشرقة في الطابق الثالث مع بلكون وإطلالة على المدينة.",
            "فيلا مستقلة في دمر مع حديقة وموقف سيارات، السعر 250000 دولار",
            "محل تجاري للإيجار في شارع الحمرا مساحة 60 متر",
            "شقة للبيع في المالكي 3 غرف وصالون، اتصل على +963 944 123 456",
            "مكتب للإيجار في أبو رمانة، طابق ثاني مع مصعد ومكيفات",
            "أرض زراعية للبيع في ريف دمشق مساحة 5 دونم قريبة من الطريق الرئيسي",
            "شقة جديدة نظيفة هادئة قريبة من المواصلات والمدارس والأسواق",
            "للتواصل عبر البريد info@example.com أو الموقع https://example.com",
            "غرفة وصالون مفروشة بالكامل في المزة فيلات غربية",
            "استوديو حديث للإيجار الشهري في الشعلان مع تدفئة وكهرباء",
            "بيت عربي قديم مرمم في باب توما يصلح مطعم أو فندق",
            "شقة 120 م2 الطابق الرابع، إطلالة على جبل قاسيون",
            "مزرعة مع بيت صغير وبئر ماء في ريف حمص",
            "عقار للاستثمار في منطقة تجارية مميزة، عائد مرتفع",
            "شقة في اللاذقية قرب البحر مفروشة للإيجار اليومي");
        Add("A pure en", "en", Expected.Clean,
            "Furnished apartment close to the metro station with a balcony",
            "A modern and spacious apartment with a balcony and an elevator",
            "Villa with garden and parking, price 250000 USD, call +963 944 123 456",
            "Quiet new apartment on the third floor with a view of the city.",
            "Shop for rent on the main street, 60 square meters, ground floor",
            "Spacious land for sale close to the road, 5 dunams, ready to build",
            "Walking distance to universities, restaurants and the market.",
            "Studio for monthly rent with heating and electricity, contact info@example.com",
            "Fully furnished two bedroom flat in a safe neighbourhood, available immediately",
            "Investment property in a prime commercial area with a high return");
        Add("A pure de", "de", Expected.Clean,
            "Helle Wohnung mit Balkon und Aufzug im dritten Stock",
            "Möblierte Wohnung in ruhiger Lage mit Garten",
            "Haus mit Garten und Garage, Preis 250000 USD",
            "Neubau mit Einbauküche, Parkett und zwei Badezimmern",
            "Geschäft zu vermieten in zentraler Lage, 60 Quadratmeter",
            "Grundstück zu verkaufen, nahe der Hauptstraße, sofort bebaubar",
            "Schöne Wohnung mit Meerblick, Kaltmiete 300 USD, Nebenkosten inklusive",
            "Ruhige helle Altbauwohnung, renoviert, mit Dachterrasse",
            "Büro in der Innenstadt mit Aufzug und Klimaanlage",
            "Wohnung mit Balkon in der Nähe der Metro und der Universität");
        Add("A pure tr", "tr", Expected.Clean,
            "Eşyalı daire merkezi konumda geniş ve temiz",
            "Satılık müstakil ev bahçeli ve otoparklı, fiyat 250000 USD",
            "Kiralık dükkan ana caddede 60 metrekare",
            "Yeni binada asansörlü geniş daire, manzaralı ve sakin",
            "Deniz manzaralı eşyalı daire günlük kiralık",
            "Arsa satılık yola yakın hemen inşaata uygun",
            "Merkezi ısıtmalı 3 odalı daire, bakımlı ve temiz",
            "Sahibinden satılık daire, metroya yakın");

        // B. A whole text in ANOTHER language than the reader's (the original shown raw): must fall back.
        Add("B whole other language", "ar", Expected.Fallback,
            "Furnished apartment close to the metro station with a balcony",
            "Helle Wohnung mit Balkon und Aufzug im dritten Stock",
            "Eşyalı daire merkezi konumda geniş ve temiz",
            "Modern apartment in a quiet area with sea view and parking");
        Add("B whole other language", "en", Expected.Fallback,
            "شقة مفروشة في المزة قرب الجامعة",
            "شقة واسعة ومشرقة في الطابق الثالث مع بلكون وإطلالة على المدينة.",
            "Helle Wohnung mit Balkon und Aufzug im dritten Stock",
            "Eşyalı daire merkezi konumda geniş ve temiz");
        Add("B whole other language", "de", Expected.Fallback,
            "شقة مفروشة في المزة قرب الجامعة",
            "Furnished apartment close to the metro station with a balcony",
            "A modern and spacious apartment with a balcony and an elevator");
        Add("B whole other language", "tr", Expected.Fallback,
            "شقة واسعة ومشرقة في الطابق الثالث مع بلكون",
            "Helle Wohnung mit Balkon und Aufzug im dritten Stock",
            "Quiet new apartment on the third floor with a view of the city.");

        // C. Foreign common words/phrases embedded in the reader's language: must fall back.
        Add("C embedded foreign words", "ar", Expected.Fallback,
            "شقة Modern Apartment في المزة",
            "شقة واسعة مع Sea View وغرفة Master Bedroom كبيرة",
            "شقة مفروشة fully furnished في المالكي",
            "فيلا مع swimming pool وحديقة كبيرة",
            "شقة للبيع near the university قرب الجامعة",
            "شقة جديدة brand new مع balcony كبير",
            "مكتب في أبو رمانة with elevator وتدفئة",
            "شقة بإطلالة sea view جميلة جداً",
            "محل للإيجار on the main street في دمشق",
            "شقة luxury في المزة");
        Add("C embedded foreign words", "en", Expected.Fallback,
            "Furnished apartment قرب الجامعة with balcony",
            "Spacious apartment للبيع close to the metro station",
            "Modern villa مع حديقة كبيرة and parking",
            "Apartment with حديقة جميلة جداً in the city",
            "Quiet apartment, غرفتين وصالون, third floor");
        Add("C embedded foreign words", "de", Expected.Fallback,
            "Helle Wohnung mit Balkon und modern furnished apartment",
            "Wohnung mit fully furnished Küche und Aufzug",
            "Möblierte Wohnung with elevator und Garten",
            "Schöne Wohnung close to the university und Metro",
            "Ruhige Wohnung, brand new, mit Balkon");
        Add("C embedded foreign words", "tr", Expected.Fallback,
            "Eşyalı daire merkezi konumda with balcony",
            "Satılık daire close to the university ve metro",
            "Yeni daire fully furnished ve temiz");

        // D. Names next to cues: kept as names (Partial) - not translated, not guessed, flagged for review.
        Add("D name after cue", "ar", Expected.Partial,
            "شقة قرب Al Noor في دمشق",
            "شقة للبيع عبر مكتب Al Noor Real Estate",
            "فيلا في حي Mezzeh Villas الغربية",
            "للتواصل مع مكتب Cham Estate",
            "شقة في شارع Baghdad Street القديم");
        Add("D name after cue", "en", Expected.Partial,
            "Furnished apartment in المزة",
            "Apartment close to the metro station near مكتب النور العقاري",
            "Spacious apartment in the district of دمر with a balcony",
            "Villa for sale at حي الشعلان close to the market",
            "Apartment near شارع بغداد with a balcony");
        Add("D name after cue", "de", Expected.Partial,
            "Wohnung in der Nähe von مكتب النور mit Balkon",
            "Möblierte Wohnung in المزة mit Aufzug",
            "Schöne Wohnung nahe حي الشعلان mit Garten");

        // E. Acronyms and neutral content: protected, never a problem.
        Add("E acronyms and neutral", "ar", Expected.Clean,
            "شقة فيها TV و A/C وWC",
            "شقة 3 غرف 120 م2 الطابق 5 اتصل +963 944 123 456",
            "للتواصل info@example.com أو https://example.com/x");
        Add("E acronyms and neutral", "en", Expected.Clean,
            "Apartment with TV and A/C, 3 rooms, 120 m2, floor 5",
            "Contact +963 944 123 456 or info@example.com");

        // F. Unsettled: a short Latin token with no evidence next to Arabic: never assumed correct because it is short.
        Add("F unsettled short token", "ar", Expected.Fallback,
            "شقة xyz",
            "شقة واسعة zorbo في المزة");

        // G. KNOWN RECALL GAP (reported, not hidden): foreign words written in the SAME script as the text and missing from the
        // detector's word lists cannot be told from names. These are labelled Fallback because a reader would not understand them.
        Add("G same-script foreign, not in lists", "de", Expected.Fallback,
            "Wohnung mit Swimmingpool und Fitness",
            "Helle Wohnung mit Rooftop Lounge und Concierge",
            "Möblierte Wohnung mit Jacuzzi und Sauna");
        Add("G same-script foreign, not in lists", "en", Expected.Fallback,
            "Apartment mit Swimmingpool und Aufzug",
            "Spacious apartment close to the metro with Kuhlschrank",
            "Furnished apartment, Wohnzimmer and bright kitchen");
        Add("G same-script foreign, not in lists", "tr", Expected.Fallback,
            "Eşyalı daire merkezi konumda with swimming pool",
            "Satılık daire, Wohnzimmer geniş ve temiz");

        // H. Hard CLEAN texts: names, brands, loan words and place names written in Latin script inside a Latin-script text.
        Add("H hard clean (names in same script)", "en", Expected.Clean,
            "Apartment in Abu Rummaneh near Hotel Sham, Damascus",
            "Villa in Mezzeh close to the Four Seasons hotel",
            "Furnished flat in Al Malki, next to the Cham Palace",
            "Office in Baghdad Street opposite the Opera House");
        Add("H hard clean (names in same script)", "de", Expected.Clean,
            "Wohnung in Berlin-Mitte nahe dem Alexanderplatz mit Balkon",
            "Möblierte Wohnung in Abu Rummaneh, Damaskus, mit Aufzug",
            "Haus in Latakia nahe dem Hotel Cham Palace");
        Add("H hard clean (names in same script)", "tr", Expected.Clean,
            "Eşyalı daire Abu Rummaneh bölgesinde, Şam, merkezi konumda",
            "Satılık villa Mezzeh mahallesinde bahçeli ve otoparklı");
        return s;
    }
}

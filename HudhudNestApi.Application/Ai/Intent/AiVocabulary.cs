namespace HudhudNestApi.Application.Ai.Intent;

/// <summary>
/// Words the rule-based understanding recognises, in Arabic (Modern Standard and Syrian), German, English and
/// Turkish. Every entry is written in the form <see cref="Locations.LocationTextNormalizer.Normalize"/> produces:
/// lower case, no diacritics, "ة" as "ه", "ى" as "ي", "أإآ" as "ا", a leading "ال" removed from words longer
/// than three letters, Turkish/German letters folded (ü → u, ş → s, ı → i, ß → ss).
/// </summary>
internal static class AiVocabulary
{
    public static readonly HashSet<string> Rent = Set(
        "ايجار", "اجار", "اجاره", "استيجار", "استئجار", "مستاجر", "بالايجار", "للايجار", "ايجاري", "اجر", "يوجر",
        "miete", "mieten", "vermietung", "mietwohnung",
        "rent", "rental", "rentals", "lease",
        "kiralik", "kira", "kiralamak");

    public static readonly HashSet<string> Sale = Set(
        "بيع", "للبيع", "شراء", "اشتري", "اشتراء", "شري", "بشتري", "تمليك", "مبيع",
        "kauf", "kaufen", "verkauf", "eigentumswohnung", "verkaufen",
        "sale", "buy", "purchase", "buying",
        "satilik", "satin", "almak");

    // Values: property type codes from PropertyTypesSeed. Generic words ("بيت", "home", "ev") are left out on
    // purpose: in Syrian usage "بيت" also means a flat, and filtering it to "house" would hide apartments.
    public static readonly Dictionary<string, string> PropertyTypes = new(StringComparer.Ordinal)
    {
        ["شقه"] = "apartment",
        ["شقق"] = "apartment",
        ["apartment"] = "apartment",
        ["apartments"] = "apartment",
        ["flat"] = "apartment",
        ["wohnung"] = "apartment",
        ["daire"] = "apartment",
        ["فيلا"] = "villa",
        ["فيلل"] = "villa",
        ["villa"] = "villa",
        ["villen"] = "villa",
        ["استوديو"] = "studio",
        ["ستوديو"] = "studio",
        ["studio"] = "studio",
        ["studyo"] = "studio",
        ["ارض"] = "residential-land",
        ["اراضي"] = "residential-land",
        ["land"] = "residential-land",
        ["grundstuck"] = "residential-land",
        ["arsa"] = "residential-land",
        ["محل"] = "shop",
        ["دكان"] = "shop",
        ["shop"] = "shop",
        ["laden"] = "shop",
        ["dukkan"] = "shop",
        ["مستودع"] = "warehouse",
        ["warehouse"] = "warehouse",
        ["lager"] = "warehouse",
        ["depo"] = "warehouse",
        ["فندق"] = "hotel",
        ["hotel"] = "hotel",
        ["otel"] = "hotel",
        ["office"] = "office",
        ["buro"] = "office",
        ["ofis"] = "office"
    };

    public static readonly HashSet<string> Agricultural = Set("زراعيه", "زراعي", "agricultural", "landwirtschaftlich", "tarla");
    public static readonly HashSet<string> Detached = Set("مستقل", "detached", "freistehend", "mustakil", "einfamilienhaus");

    public static readonly HashSet<string> RoomWords = Set(
        "غرف", "غرفه", "اوض", "اوضه", "اوضات", "غرفات",
        "zimmer", "zi", "zimmerwohnung", "raum", "raume",
        "room", "rooms", "bedroom", "bedrooms", "bed", "beds", "br",
        "oda", "odali");

    /// <summary>Dual forms that already carry the number two.</summary>
    public static readonly HashSet<string> TwoRooms = Set("غرفتين", "غرفتان", "اوضتين");

    public static readonly HashSet<string> AreaWords = Set(
        "م2", "م", "متر", "امتار", "مترمربع", "مربع",
        "m2", "m", "qm", "sqm", "meter", "metre", "meters", "quadratmeter", "square",
        "metrekare");

    public static readonly HashSet<string> FloorWords = Set(
        "طابق", "طوابق", "دور",
        "floor", "storey", "story",
        "etage", "stock", "og", "stockwerk", "obergeschoss",
        "kat", "katta", "katli");

    public static readonly HashSet<string> GroundWords = Set(
        "ارضي", "ارضيه", "ground", "erdgeschoss", "eg", "parterre", "hochparterre", "zemin", "giris");

    public static readonly HashSet<string> Negations = Set(
        "مو", "ما", "مش", "غير", "لا", "بدون", "بلا", "ماني", "مابدي", "ومو", "ومش", "وغير", "ولا", "وبدون", "وما", "مابدنا",
        "not", "no", "without", "nicht", "kein", "keine", "keinen", "ohne",
        "degil", "olmasin", "olmayan", "istemiyorum", "haric");

    public static readonly HashSet<string> Above = Set("فوق", "اعلي", "above", "over", "uber", "oberhalb", "ustu", "ustunde");
    public static readonly HashSet<string> Below = Set("تحت", "اقل", "دون", "below", "under", "unter", "unterhalb", "altinda");
    public static readonly HashSet<string> UpTo = Set(
        "لحد", "لحدود", "حدود", "بحدود", "حتي", "لغايه", "اقصي", "maximal", "max", "bis", "hochstens",
        "upto", "up", "maximum", "most", "kadar", "fazla", "maksimum", "budget");
    public static readonly HashSet<string> AtLeast = Set(
        "اكثر", "ابتداء", "ab", "mindestens", "least", "minimum", "min", "from", "az", "itibaren");
    public static readonly HashSet<string> Between = Set("بين", "zwischen", "between", "arasinda", "arasi");

    public static readonly Dictionary<string, decimal> Multipliers = new(StringComparer.Ordinal)
    {
        ["الف"] = 1_000m,
        ["الاف"] = 1_000m,
        ["آلاف"] = 1_000m,
        ["k"] = 1_000m,
        ["tausend"] = 1_000m,
        ["thousand"] = 1_000m,
        ["bin"] = 1_000m,
        ["tsd"] = 1_000m,
        ["مليون"] = 1_000_000m,
        ["ملايين"] = 1_000_000m,
        ["million"] = 1_000_000m,
        ["millionen"] = 1_000_000m,
        ["mio"] = 1_000_000m,
        ["milyon"] = 1_000_000m,
        ["مليار"] = 1_000_000_000m,
        ["milliarde"] = 1_000_000_000m,
        ["milliarden"] = 1_000_000_000m,
        ["billion"] = 1_000_000_000m,
        ["milyar"] = 1_000_000_000m
    };

    public static readonly Dictionary<string, string> Currencies = new(StringComparer.Ordinal)
    {
        ["دولار"] = "USD",
        ["دولارات"] = "USD",
        ["usd"] = "USD",
        ["dollar"] = "USD",
        ["dollars"] = "USD",
        ["dolar"] = "USD",
        ["ليره"] = "SYP",
        ["ليرات"] = "SYP",
        ["syp"] = "SYP",
        ["سوري"] = "SYP",
        ["سوريه"] = "SYP",
        ["لس"] = "SYP",
        ["يورو"] = "EUR",
        ["euro"] = "EUR",
        ["eur"] = "EUR",
        ["tl"] = "TRY",
        ["try"] = "TRY",
        ["lirasi"] = "TRY"
    };

    public static readonly Dictionary<string, int> NumberWords = new(StringComparer.Ordinal)
    {
        ["واحد"] = 1,
        ["وحده"] = 1,
        ["اثنين"] = 2,
        ["اتنين"] = 2,
        ["تنين"] = 2,
        ["ثنين"] = 2,
        ["ثلاث"] = 3,
        ["ثلاثه"] = 3,
        ["تلات"] = 3,
        ["تلاته"] = 3,
        ["تلت"] = 3,
        ["اربع"] = 4,
        ["اربعه"] = 4,
        ["خمس"] = 5,
        ["خمسه"] = 5,
        ["ست"] = 6,
        ["سته"] = 6,
        ["سبع"] = 7,
        ["سبعه"] = 7,
        ["ثمان"] = 8,
        ["ثماني"] = 8,
        ["تمن"] = 8,
        ["تماني"] = 8,
        ["one"] = 1,
        ["two"] = 2,
        ["three"] = 3,
        ["four"] = 4,
        ["five"] = 5,
        ["six"] = 6,
        ["eins"] = 1,
        ["ein"] = 1,
        ["zwei"] = 2,
        ["drei"] = 3,
        ["vier"] = 4,
        ["funf"] = 5,
        ["sechs"] = 6,
        ["iki"] = 2,
        ["uc"] = 3,
        ["dort"] = 4,
        ["bes"] = 5,
        ["alti"] = 6
    };

    public static readonly Dictionary<string, int> Ordinals = new(StringComparer.Ordinal)
    {
        ["اول"] = 1,
        ["ثاني"] = 2,
        ["تاني"] = 2,
        ["ثالث"] = 3,
        ["تالت"] = 3,
        ["رابع"] = 4,
        ["خامس"] = 5,
        ["سادس"] = 6,
        ["سابع"] = 7,
        ["ثامن"] = 8,
        ["تامن"] = 8,
        ["تاسع"] = 9,
        ["عاشر"] = 10,
        ["first"] = 1,
        ["second"] = 2,
        ["third"] = 3,
        ["fourth"] = 4,
        ["fifth"] = 5,
        ["sixth"] = 6,
        ["seventh"] = 7,
        ["eighth"] = 8,
        ["ninth"] = 9,
        ["tenth"] = 10,
        ["ersten"] = 1,
        ["erste"] = 1,
        ["zweiten"] = 2,
        ["zweite"] = 2,
        ["dritten"] = 3,
        ["dritte"] = 3,
        ["vierten"] = 4,
        ["vierte"] = 4,
        ["funften"] = 5,
        ["funfte"] = 5
    };

    public static readonly HashSet<string> OrdinalSuffixes = Set("st", "nd", "rd", "th");

    public static readonly HashSet<string> Elevator = Set("مصعد", "اسانسير", "اصانصير", "elevator", "lift", "aufzug", "fahrstuhl", "asansor", "asansorlu");
    public static readonly HashSet<string> Balcony = Set("بلكون", "بلكونه", "بلكونات", "شرفه", "برنده", "balcony", "balkon", "balkonlu");
    public static readonly HashSet<string> Parking = Set("موقف", "كراج", "باركينغ", "parking", "garage", "parkplatz", "tiefgarage", "stellplatz", "otopark", "garaj");

    /// <summary>Descriptors passed on as search words (the listing search matches any of them).</summary>
    public static readonly Dictionary<string, string[]> Descriptors = new(StringComparer.Ordinal)
    {
        ["مفروش"] = ["مفروش", "furnished"],
        ["مفروشه"] = ["مفروش", "furnished"],
        ["furnished"] = ["مفروش", "furnished"],
        ["mobliert"] = ["مفروش", "möbliert"],
        ["esyali"] = ["مفروش", "eşyalı"],
        ["طابو"] = ["طابو"],
        ["اطلاله"] = ["إطلالة", "view"],
        ["view"] = ["إطلالة", "view"],
        ["aussicht"] = ["إطلالة", "Aussicht"],
        ["manzara"] = ["إطلالة", "manzara"],
        ["حديقه"] = ["حديقة", "garden"],
        ["garden"] = ["حديقة", "garden"],
        ["garten"] = ["حديقة", "Garten"],
        ["bahce"] = ["حديقة", "bahçe"],
        ["لوكس"] = ["لوكس", "luxury"],
        ["luxury"] = ["لوكس", "luxury"],
        ["luxus"] = ["لوكس", "Luxus"],
        ["luks"] = ["لوكس", "lüks"],
        ["مسبح"] = ["مسبح", "pool"],
        ["pool"] = ["مسبح", "pool"],
        ["havuz"] = ["مسبح", "havuz"]
    };

    public static readonly HashSet<string> Cheapest = Set("ارخص", "رخيص", "رخيصه", "cheapest", "cheap", "cheaper", "gunstig", "gunstigste", "billig", "billigste", "ucuz");
    public static readonly HashSet<string> Expensive = Set("اغلي", "غالي", "expensive", "teuerste", "teuer", "pahali");
    public static readonly HashSet<string> Largest = Set("اكبر", "اوسع", "largest", "biggest", "bigger", "grosste", "grosser", "buyuk");
    public static readonly HashSet<string> Newest = Set("احدث", "newest", "latest", "neueste", "yeni");

    public static readonly HashSet<string> Highest = Set("اعلي", "highest", "top", "oberste", "hochste");
    public static readonly HashSet<string> Lowest = Set("اخفض", "lowest", "niedrigste", "unterste");

    /// <summary>Marks the word(s) after it as a place: "في المزة", "in Damaskus", "near Aleppo".</summary>
    public static readonly HashSet<string> PlaceMarkers = Set(
        "في", "بمنطقه", "منطقه", "حي", "بحي", "قرب", "جنب", "بجانب", "عند", "مدينه",
        "in", "im", "near", "around", "bei", "nahe", "naher", "um",
        "civari", "civarinda", "yakin", "yakininda");

    /// <summary>Arabic clitics written together with the next word: "بالمزة", "والمالكي", "لللاذقية".</summary>
    public static readonly string[] ArabicPrefixes = ["بال", "وال", "فال", "كال", "لل", "ب", "و", "ل", "ف"];

    public static readonly HashSet<string> Refinement = Set(
        "كمان", "بس", "طيب", "وكمان", "ارخص", "اكبر", "بدون", "مع",
        "also", "only", "just", "and", "with", "auch", "nur", "und", "mit", "ama", "sadece", "ve", "ile");

    public static readonly HashSet<string> Help = Set(
        "مرحبا", "اهلا", "سلام", "هاي", "مساعده", "ساعدني", "بتعمل", "تعمل", "شو", "مين",
        "hello", "hi", "hey", "help", "hallo", "hilfe", "servus", "merhaba", "selam", "yardim");

    public static readonly HashSet<string> ValuationWords = Set(
        "يسوي", "بيسوي", "يساوي", "تقييم", "قيمه", "تثمين", "سعر", "بكم", "بكام", "تقدير", "قدر", "worth", "valuation", "value", "appraisal",
        "wert", "bewertung", "bewerten", "wertermittlung", "degeri", "eder", "deger");

    public static readonly HashSet<string> Possessive = Set(
        "بيتي", "شقتي", "محلي", "عقاري", "منزلي", "my", "mein", "meine", "meines", "meinen", "benim", "evim", "dairem");

    public static readonly Dictionary<string, string> LanguageRequests = new(StringComparer.Ordinal)
    {
        ["english"] = "en",
        ["englisch"] = "en",
        ["ingilizce"] = "en",
        ["بالانجليزي"] = "en",
        ["بالانكليزي"] = "en",
        ["بالانجليزيه"] = "en",
        ["deutsch"] = "de",
        ["german"] = "de",
        ["almanca"] = "de",
        ["بالالماني"] = "de",
        ["بالالمانيه"] = "de",
        ["turkish"] = "tr",
        ["turkisch"] = "tr",
        ["turkce"] = "tr",
        ["بالتركي"] = "tr",
        ["بالتركيه"] = "tr",
        ["arabic"] = "ar",
        ["arabisch"] = "ar",
        ["arapca"] = "ar",
        ["بالعربي"] = "ar",
        ["بالعربيه"] = "ar"
    };

    /// <summary>
    /// Stop words that are still part of a two-word place name ("حلب الجديدة", "Yeni Mahalle"): never a place on their
    /// own, but kept as the second word of a pair.
    /// </summary>
    public static readonly HashSet<string> PlaceAdjectives = Set("جديد", "جديده", "كبير", "كبيره", "صغير", "صغيره", "new", "neu", "yeni");

    /// <summary>Words that are never a place even when nothing else claims them.</summary>
    public static readonly HashSet<string> StopWords = Set(
        // Arabic (MSA and Syrian)
        "بدي", "بدنا", "ابحث", "بحث", "اريد", "ارغب", "عن", "على", "علي", "الي", "او", "اي", "ايش", "شو", "في", "فيه",
        "شي", "شيء", "عندكم", "عندك", "هل", "يوجد", "موجود", "لو", "سمحت", "رجاء", "من", "مع", "هي", "هو", "هاد", "هيك",
        "فيها", "فيهم", "فيا", "وبدي", "بدها", "بدو", "بسعر", "سعره", "سعرها", "مساحه", "بمساحه", "مساحتها", "حدود", "بحدود", "تقريبا",
        "حلو", "منيح", "قريب", "قريبه", "بيت", "منزل", "دار", "سكن", "عقار", "عقارات", "سعر", "حقو", "حقها", "حق", "ب", "و",
        "ال", "يكون", "تكون", "كون", "يلي", "اللي", "الذي", "التي", "ريت", "ياريت", "جديد", "جديده", "نظيف", "نضيف",
        "عيله", "عائله", "صغيره", "كبيره", "صغير", "كبير", "بالشهر", "شهري", "شهر", "سنه", "سنوي", "مكتب", "عقاري", "كم",
        // German
        "ich", "suche", "eine", "einen", "ein", "der", "die", "das", "den", "dem", "mit", "und", "oder", "fur", "von", "zu",
        "zur", "zum", "antworte", "antwort", "gerne", "bitte", "wohnen", "haus", "immobilie", "immobilien", "neu", "warm", "kalt", "monat", "pro",
        // English
        "i", "looking", "for", "a", "an", "the", "want", "need", "with", "and", "or", "to", "of", "please", "house", "home",
        "property", "new", "month", "per", "is", "there", "any", "find", "me", "show", "what", "how", "much",
        "answer", "reply", "respond", "write", "can", "you", "around",
        // Turkish
        "ariyorum", "bir", "icin", "ve", "ile", "bana", "lutfen", "ev", "konut", "yeni", "aylik", "ay", "te", "ta", "de",
        "da", "den", "dan", "olan", "istiyorum", "var", "mi", "mu", "cevap", "ver", "yaz");

    private static HashSet<string> Set(params string[] words) => new(words, StringComparer.Ordinal);
}

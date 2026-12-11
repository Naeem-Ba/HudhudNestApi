namespace HudhudNestApi.Application.Listings.Translations.Quality;

/// <summary>
/// Classifies the groups of words of a text relative to the language a visitor reads. Rule of thumb: nothing is assumed correct
/// because it is short, and nothing is assumed to be a name because it starts with a capital letter. A group is judged by evidence:
/// words known to belong to another language, the script, a name cue before it ("مكتب", "Street", "in", ...), and its shape.
/// What no evidence can settle is <see cref="SegmentClass.Uncertain"/> (kept for review), never guessed.
///
/// Limits, stated on purpose: foreign words are recognised through the word lists of <see cref="ListingLanguageDetector"/> plus the
/// short vocabularies below, so an unknown foreign word written in the SAME script as the text (e.g. an English word missing from
/// the lists inside a German sentence) cannot be told from a name. That recall gap is measured in the S1 report; the approved terms
/// (S2) and the location catalogue (S4) are what close it.
/// </summary>
public static class SegmentClassifier
{
    private static readonly HashSet<string> StrongCuesLatin = new(StringComparer.OrdinalIgnoreCase)
    {
        "office","street","str","road","district","quarter","neighbourhood","neighborhood","agency","company","realty","estate",
        "büro","buro","straße","strasse","bezirk","viertel","stadtteil","gasse","immobilien","makler",
        "ofis","sokak","cadde","mahalle","mahallesi","semt","emlak","gayrimenkul"
    };

    private static readonly HashSet<string> StrongCuesArabic = new(StringComparer.Ordinal)
    {
        "مكتب","شركة","مؤسسة","مجموعة","حي","شارع","منطقة","ساحة","دوار","مدينة","محافظة","جادة","طريق","عقارات","للعقارات"
    };

    private static readonly HashSet<string> WeakCues = new(StringComparer.OrdinalIgnoreCase)
    {
        "in","near","at","bei","nahe","im","am","to","by","nearby","yakın","yakin","içinde","icinde",
        "في","قرب","بجانب","بالقرب","بمنطقة","عند","ضمن","داخل"
    };

    /// <summary>Common listing words that are never names even when capitalised ("Sea", "Master", "Parking"...), on top of the detector's lists.</summary>
    private static readonly HashSet<string> ExtraLatinVocabulary = new(StringComparer.OrdinalIgnoreCase)
    {
        "sea","master","parking","garage","lift","terrace","roof","rooftop","penthouse","duplex","studio","suite","lobby","reception",
        "security","pool","gym","central","heating","cooling","ac","wifi","internet","fully","partly","corner","ground","top","first",
        "second","third","fourth","new","old","luxury","deluxe","premium","high","low","large","small","big","sunny","bright","cozy",
        "walking","distance","station","metro","bus","school","hospital","university","market","mall","park","beach","mountain","city",
        "centre","center","downtown","noble","exclusive","investment","ready","immediately","negotiable","price","area","per","month",
        "year","night","day","deposit","contact","call","please","only","all","every","with","without","very","well","nice","great",
        "balkon","terrasse","garage","tiefgarage","stellplatz","heizung","fußbodenheizung","parkett","einbauküche","wohnzimmer","bad",
        "dusche","keller","dachterrasse","meerblick","zentral","ruhig","hell","modern","neu","groß","klein","ideal","sofort","frei"
    };

    /// <summary>Loan words shared by the Latin-script languages (the detector's lists put each in one language only): they never mark a word as foreign.</summary>
    private static readonly HashSet<string> SharedLoanwords = new(StringComparer.OrdinalIgnoreCase)
    {
        "metro","villa","salon","hotel","park","internet","taxi","bank","plaza","garage","lift","terrace","balkon","balcony","studio","suite",
        "center","centre","zentral","mall","restaurant","cafe","café","bar","service","standard","komfort","comfort","penthouse","duplex"
    };

    private static readonly HashSet<string> ArabicVocabulary = new(StringComparer.Ordinal)
    {
        "شقة","شقق","مفروشة","مفروش","غرفة","غرف","طابق","الطابق","بلكون","شرفة","واسعة","واسع","مشرقة","إطلالة","اطلالة","مطبخ","حمام","مصعد",
        "موقف","للبيع","للإيجار","للايجار","جديدة","جديد","نظيفة","هادئة","قريبة","قريب","سعر","مساحة","فيلا","محل","منزل","بيت","عقار","أرض",
        "ارض","مكيف","تدفئة","كهرباء","ماء","إيجار","ايجار","بيع","مميزة","مميز","فخمة","ممتازة","ممتاز","حديثة","حديث","جاهزة","مطلة","على",
        "البحر","المدينة","الجبل","الشارع","الرئيسي","مع","و","من","إلى","الى","غير","بدون","فقط","جدا","جداً","كبيرة","كبير","صغيرة","صغير"
    };

    private sealed record Group(List<WordToken> Words, string? DominantLanguage);

    public static IReadOnlyList<SegmentFinding> Classify(string text, string target, IReadOnlyList<WordToken> words)
    {
        var findings = new List<SegmentFinding>();
        if (words.Count == 0) return findings;

        var targetIsArabic = target == "ar";

        foreach (var run in Runs(words))
        {
            foreach (var group in SplitIntoGroups(run, target, targetIsArabic))
            {
                var finding = Judge(group, run, words, target, targetIsArabic);
                if (finding is not null) findings.Add(finding);
            }
        }
        return findings;
    }

    // Consecutive words of one script with no break between them.
    private static IEnumerable<List<WordToken>> Runs(IReadOnlyList<WordToken> words)
    {
        var current = new List<WordToken>();
        foreach (var w in words)
        {
            if (current.Count > 0 && (w.BreakBefore || w.Script != current[^1].Script))
            {
                yield return current;
                current = new List<WordToken>();
            }
            current.Add(w);
        }
        if (current.Count > 0) yield return current;
    }

    private static IEnumerable<Group> SplitIntoGroups(List<WordToken> run, string target, bool targetIsArabic)
    {
        var script = run[0].Script;

        // Arabic and other scripts: one group. Latin text for an Arabic reader: one group (every Latin word is foreign to them).
        if (script != WordScript.Latin || targetIsArabic)
        {
            yield return new Group(run, null);
            yield break;
        }

        // Latin text for a Latin reader: only words that point to ANOTHER language than the one the reader reads form a foreign group.
        // Words of one or two letters ("in", "am", "ev", "ve") and shared loan words ("metro", "villa") are too ambiguous to mark a language.
        var tags = run.Select(w => w.Text.Length < 3 || SharedLoanwords.Contains(w.Text) ? null : ListingLanguageDetector.EvidenceOf(w.Text).Single).ToList();
        var foreign = tags.Select(t => t is not null && t != target).ToList();
        var assigned = new bool[run.Count];

        for (var i = 0; i < run.Count; i++)
        {
            if (!foreign[i] || assigned[i]) continue;
            var lang = tags[i]!;
            var start = i;
            var end = i;
            while (end + 1 < run.Count && foreign[end + 1] && tags[end + 1] == lang) end++;
            // Up to two untagged words glued to the group belong to it ("Sea View": "Sea" has no evidence, "View" does).
            var added = 0;
            while (start > 0 && !assigned[start - 1] && tags[start - 1] is null && !foreign[start - 1] && added < 2 && run[start - 1].Text.Length >= 2) { start--; added++; }
            added = 0;
            while (end + 1 < run.Count && tags[end + 1] is null && !foreign[end + 1] && added < 2 && run[end + 1].Text.Length >= 2) { end++; added++; }
            for (var k = start; k <= end; k++) assigned[k] = true;
            yield return new Group(run.GetRange(start, end - start + 1), lang);
            i = end;
        }
    }

    private static SegmentFinding? Judge(Group group, List<WordToken> run, IReadOnlyList<WordToken> all, string target, bool targetIsArabic)
    {
        var ws = group.Words.Where(w => w.Text.Length >= 2 || w.Script != WordScript.Latin).ToList();
        if (ws.Count == 0) return null; // single letters: never judged

        var script = ws[0].Script;
        var start = ws[0].Start;
        var length = ws[^1].Start + ws[^1].Length - start;
        var scriptName = script switch { WordScript.Arabic => "arabic", WordScript.Latin => "latin", _ => "other" };
        SegmentFinding Make(SegmentClass c, double conf, string? cue = null) =>
            new(start, length, c, scriptName, group.DominantLanguage ?? (script == WordScript.Arabic ? "ar" : null), conf, ws.Count, cue);

        // Arabic words for an Arabic reader are the target language itself.
        if (script == WordScript.Arabic && targetIsArabic) return null;
        if (script == WordScript.Other) return Make(SegmentClass.UnresolvedForeign, 0.95);

        // Acronyms ("A", "TV", "WC"): protected, not judged.
        if (script == WordScript.Latin && ws.All(w => w.AllCaps && w.Text.Length <= 4)) return Make(SegmentClass.Protected, 0.8);

        var (cue, strong) = FindCue(group.Words[0], all);
        var firstStrong = script == WordScript.Arabic && StrongCuesArabic.Contains(ws[0].Text);
        var clauseInitial = ws[0].ClauseStart && cue is null;

        if (script == WordScript.Arabic)
        {
            // Arabic text inside a Latin-script text: a place or office name, or an Arabic phrase that was never translated.
            var vocabulary = ws.Any(w => ArabicVocabulary.Contains(w.Text));
            if (firstStrong && ws.Count <= 6 && !ws.Skip(1).Any(w => ArabicVocabulary.Contains(w.Text)))
                return Make(SegmentClass.LikelyName, 0.9, ws[0].Text);
            if (vocabulary || ws.Count > 3) return Make(SegmentClass.UnresolvedForeign, 0.95);
            if (cue is not null) return Make(SegmentClass.LikelyName, strong ? 0.8 : 0.6, cue);
            return Make(SegmentClass.Uncertain, 0.4);
        }

        // Latin group.
        var vocab = ws.Any(w => ListingLanguageDetector.EvidenceOf(w.Text).Any || ExtraLatinVocabulary.Contains(w.Text));
        var allTitle = ws.All(w => w.TitleCase);

        if (vocab)
        {
            // Several capitalised words with vocabulary in them may still be a proper name ("Sea View Hotel"): not assumed either way.
            if (allTitle && ws.Count >= 2 && !clauseInitial) return Make(SegmentClass.Uncertain, 0.5, cue);
            var evidenced = ws.Count(w => ListingLanguageDetector.EvidenceOf(w.Text).Any);
            return Make(SegmentClass.UnresolvedForeign, evidenced >= 2 ? 0.9 : 0.75);
        }

        if (allTitle && !clauseInitial) return Make(SegmentClass.LikelyName, strong ? 0.9 : cue is not null ? 0.7 : 0.55, cue);
        if (strong) return Make(SegmentClass.LikelyName, 0.7, cue);
        return Make(SegmentClass.Uncertain, 0.3);
    }

    // The cue is looked up among the two words before the group, never across a break (comma, full stop, line end).
    private static (string? Cue, bool Strong) FindCue(WordToken first, IReadOnlyList<WordToken> all)
    {
        var index = -1;
        for (var i = 0; i < all.Count; i++)
            if (all[i].Start == first.Start) { index = i; break; }
        if (index <= 0 || first.BreakBefore) return (null, false);

        for (var back = 1; back <= 2 && index - back >= 0; back++)
        {
            var w = all[index - back];
            if (StrongCuesArabic.Contains(w.Text) || StrongCuesLatin.Contains(w.Text)) return (w.Text, true);
            if (WeakCues.Contains(w.Text)) return (w.Text, false);
            if (w.BreakBefore) break;
        }
        return (null, false);
    }
}

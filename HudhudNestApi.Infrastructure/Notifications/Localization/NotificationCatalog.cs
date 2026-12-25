using System.Globalization;
using System.Text;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Infrastructure.Notifications.Localization;

/// <summary>
/// Every notification sentence in every supported language, in one place. Arabic is the original
/// wording, kept word for word. Turkish lives in NotificationCatalog.Turkish.cs. A missing translation
/// falls back to English, then Arabic, and never produces a raw key in front of a user.
/// Placeholders are {name}; user-written values are inserted verbatim and are never interpreted
/// as placeholders themselves (single pass), and the result is plain text, not markup.
/// </summary>
public static partial class NotificationCatalog
{
    private sealed record Entry(string Ar, string En, string De);

    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal)
    {
        // ---- placeholders used when a name or title is blank ----
        ["generic.user"] = new("مستخدم", "A user", "Ein Nutzer"),
        ["generic.the_user"] = new("المستخدم", "The user", "Der Nutzer"),
        ["generic.property"] = new("العقار", "the property", "die Immobilie"),
        ["generic.property_noun"] = new("عقار", "property", "Immobilie"),
        ["generic.saved_search"] = new("بحثك المحفوظ", "your saved search", "Ihre gespeicherte Suche"),
        ["generic.agency"] = new("مكتب عقاري", "a real-estate agency", "eine Immobilienagentur"),
        ["generic.agency_member"] = new("عضو المكتب", "an agency member", "ein Agenturmitarbeiter"),

        // ---- push text without names (the default preview level); one per name-bearing category ----
        ["push.generic.messages"] = new(
            "لديك رسالة جديدة بخصوص عقار تتابعه",
            "You have a new message about a property you follow",
            "Sie haben eine neue Nachricht zu einer Immobilie, die Sie verfolgen"),
        ["push.generic.visits"] = new(
            "توجد مستجدات بشأن موعد معاينة",
            "There is an update about a viewing",
            "Es gibt Neuigkeiten zu einem Besichtigungstermin"),
        ["push.generic.short-stay"] = new(
            "توجد مستجدات بشأن حجز الإقامة القصيرة",
            "There is an update about a short-stay booking",
            "Es gibt Neuigkeiten zu einer Kurzaufenthalts-Buchung"),
        ["push.generic.services"] = new(
            "وصل تحديث بخصوص طلب خدمة",
            "There is an update about a service request",
            "Es gibt Neuigkeiten zu einer Serviceanfrage"),
        ["push.generic.agency"] = new(
            "لديك إشعار جديد من المكتب العقاري",
            "You have a new notification about an agency",
            "Sie haben eine neue Benachrichtigung zu einem Büro"),
        ["push.generic.social"] = new(
            "وصلك تقييم جديد",
            "You received a new rating",
            "Sie haben eine neue Bewertung erhalten"),

        // ---- outer messages ----
        ["msg.new_message"] = new(
            "أرسل لك {sender} رسالة جديدة.",
            "{sender} sent you a new message.",
            "{sender} hat Ihnen eine neue Nachricht gesendet."),
        ["msg.property_status_changed"] = new(
            "تغيّرت حالة عقارك '{title}': {detail}",
            "The status of your property '{title}' changed: {detail}",
            "Der Status Ihrer Immobilie '{title}' hat sich geändert: {detail}"),
        ["msg.property_price_changed"] = new(
            "تغيّر سعر عقارك '{title}': {detail}",
            "The price of your property '{title}' changed: {detail}",
            "Der Preis Ihrer Immobilie '{title}' hat sich geändert: {detail}"),
        ["msg.property_published"] = new(
            "تم نشر العقار '{title}' بنجاح.",
            "The property '{title}' was published successfully.",
            "Die Immobilie '{title}' wurde erfolgreich veröffentlicht."),
        ["msg.property_unpublished"] = new(
            "تم إلغاء نشر العقار '{title}'.",
            "The property '{title}' was unpublished.",
            "Die Veröffentlichung der Immobilie '{title}' wurde aufgehoben."),
        ["msg.visit_requested"] = new(
            "طلب زيارة جديد لعقارك '{title}': {detail}",
            "New visit request for your property '{title}': {detail}",
            "Neue Besichtigungsanfrage für Ihre Immobilie '{title}': {detail}"),
        ["msg.visit_confirmed"] = new(
            "تم تأكيد موعد زيارتك لعقار '{title}': {detail}",
            "Your visit to '{title}' was confirmed: {detail}",
            "Ihr Besichtigungstermin für '{title}' wurde bestätigt: {detail}"),
        ["msg.visit_declined"] = new(
            "تم رفض طلب زيارتك لعقار '{title}': {detail}",
            "Your visit request for '{title}' was declined: {detail}",
            "Ihre Besichtigungsanfrage für '{title}' wurde abgelehnt: {detail}"),
        ["msg.visit_cancelled"] = new(
            "ألغى الزائر طلب الزيارة لعقارك '{title}': {detail}",
            "The visitor cancelled the visit request for your property '{title}': {detail}",
            "Der Besucher hat die Besichtigungsanfrage für Ihre Immobilie '{title}' storniert: {detail}"),
        ["msg.visit_reschedule_proposed"] = new(
            "اقترح مالك العقار '{title}' موعداً بديلاً لزيارتك: {detail}",
            "The owner of '{title}' proposed another time for your visit: {detail}",
            "Der Eigentümer von '{title}' hat einen anderen Besichtigungstermin vorgeschlagen: {detail}"),
        ["msg.visit_reschedule_accepted"] = new(
            "وافق الزائر على الموعد البديل لزيارة عقارك '{title}': {detail}",
            "The visitor accepted the alternative time for your property '{title}': {detail}",
            "Der Besucher hat den alternativen Termin für Ihre Immobilie '{title}' akzeptiert: {detail}"),
        ["msg.visit_reschedule_declined"] = new(
            "رفض الزائر الموعد البديل لزيارة عقارك '{title}': {detail}",
            "The visitor declined the alternative time for your property '{title}': {detail}",
            "Der Besucher hat den alternativen Termin für Ihre Immobilie '{title}' abgelehnt: {detail}"),
        ["msg.property_update_default"] = new(
            "تحديث على العقار '{title}': {detail}",
            "Update on the property '{title}': {detail}",
            "Aktualisierung zur Immobilie '{title}': {detail}"),
        ["msg.favorite_price_changed"] = new(
            "تغيّر سعر عقار محفوظ لديك '{title}': {detail}",
            "The price of a property you saved, '{title}', changed: {detail}",
            "Der Preis einer gespeicherten Immobilie, '{title}', hat sich geändert: {detail}"),
        ["msg.search_request_match"] = new(
            "عقار '{title}' يناسب طلب البحث الخاص بك.",
            "The property '{title}' fits your search request.",
            "Die Immobilie '{title}' passt zu Ihrem Suchauftrag."),
        ["msg.search_request_proposal"] = new(
            "اقترح معلن العقار '{title}' لطلب البحث الخاص بك. بياناتك لم تُكشف له.",
            "An advertiser suggested the property '{title}' for your search request. Your details were not shared.",
            "Ein Anbieter hat die Immobilie '{title}' für Ihren Suchauftrag vorgeschlagen. Ihre Daten wurden nicht weitergegeben."),
        ["msg.listing_demand_match"] = new(
            "{count} طلب بحث جديد يناسب عقارك '{title}'. يمكنك اقتراحه على أصحابها دون معرفة هوياتهم.",
            "{count} new search request(s) fit your property '{title}'. You can suggest it without seeing who asked.",
            "{count} neue Suchauftrag/Suchaufträge passen zu Ihrer Immobilie '{title}'. Sie können sie vorschlagen, ohne die Suchenden zu sehen."),
        ["msg.referral_qualified"] = new(
            "أحد الأشخاص الذين دعوتهم أكمل شروط الدعوة. شكرًا لك!",
            "Someone you invited has completed the invitation conditions. Thank you!",
            "Eine von Ihnen eingeladene Person hat die Bedingungen der Einladung erfüllt. Danke!"),
        ["msg.saved_search_digest"] = new(
            "{count} عقار جديد يطابق '{search}' منذ آخر ملخص.",
            "{count} new propert(y/ies) match '{search}' since the last summary.",
            "{count} neue Immobilie(n) passen seit der letzten Zusammenfassung zu '{search}'."),
        ["msg.saved_search_match"] = new(
            "عقار جديد '{title}' يطابق '{search}'.",
            "A new property '{title}' matches '{search}'.",
            "Eine neue Immobilie '{title}' passt zu '{search}'."),
        ["msg.user_rated"] = new(
            "قيّمك {rater} بمتوسط {score}/5 على صفحتك الشخصية.",
            "{rater} rated you {score}/5 on average on your profile.",
            "{rater} hat Sie auf Ihrem Profil mit durchschnittlich {score}/5 bewertet."),
        ["msg.agency_member_inquiry"] = new(
            "استفسار جديد: أرسل {customer} رسالة إلى {member} بخصوص '{title}' (مكتب '{agency}').",
            "New inquiry: {customer} sent a message to {member} about '{title}' (agency '{agency}').",
            "Neue Anfrage: {customer} hat {member} eine Nachricht zu '{title}' gesendet (Agentur '{agency}')."),
        ["msg.agency_invitation_received"] = new(
            "دعاك {inviter} للانضمام إلى مكتب '{agency}'. راجع دعواتك لقبولها أو رفضها.",
            "{inviter} invited you to join the agency '{agency}'. Review your invitations to accept or decline.",
            "{inviter} hat Sie eingeladen, der Agentur '{agency}' beizutreten. Prüfen Sie Ihre Einladungen, um sie anzunehmen oder abzulehnen."),
        ["msg.agency_invitation_accepted"] = new(
            "قبل {name} دعوة الانضمام إلى مكتبك.",
            "{name} accepted the invitation to join your agency.",
            "{name} hat die Einladung zu Ihrer Agentur angenommen."),
        ["msg.agency_invitation_declined"] = new(
            "رفض {name} دعوة الانضمام إلى مكتبك.",
            "{name} declined the invitation to join your agency.",
            "{name} hat die Einladung zu Ihrer Agentur abgelehnt."),
        ["msg.valuation_expired_with_estimate"] = new(
            "انتهت مهلة 24 ساعة لطلب التقييم الخاص بك. كان لديك تقدير مبدئي مبني على إعلانات مشابهة، لكن لم يكتمل التقييم النهائي ضمن المهلة المحددة.",
            "The 24-hour window for your valuation request has ended. You had a preliminary estimate based on similar listings, but the final valuation was not completed in time.",
            "Die 24-Stunden-Frist für Ihre Bewertungsanfrage ist abgelaufen. Sie hatten eine vorläufige Schätzung auf Basis ähnlicher Anzeigen, die endgültige Bewertung wurde jedoch nicht fristgerecht abgeschlossen."),
        ["msg.valuation_expired_no_estimate"] = new(
            "انتهت مهلة 24 ساعة لطلب التقييم الخاص بك دون التوصل إلى تقدير. يمكنك تقديم طلب تقييم جديد.",
            "The 24-hour window for your valuation request has ended without an estimate. You can submit a new valuation request.",
            "Die 24-Stunden-Frist für Ihre Bewertungsanfrage ist ohne Schätzung abgelaufen. Sie können eine neue Bewertungsanfrage stellen."),
        ["msg.valuation_office_invitation_expired"] = new(
            "انتهت صلاحية دعوة تقييم عقاري دون تقديم رد من مكتبك ضمن المهلة المحددة.",
            "A property valuation invitation expired without a response from your agency within the deadline.",
            "Eine Einladung zur Immobilienbewertung ist abgelaufen, ohne dass Ihre Agentur innerhalb der Frist geantwortet hat."),
        ["msg.valuation_office_invited"] = new(
            "طلب تقييم عقار جديد في منطقتك بانتظار رأي مكتبك في السعر خلال 24 ساعة.",
            "A new property valuation request in your area is waiting for your agency's price opinion within 24 hours.",
            "Eine neue Bewertungsanfrage in Ihrer Gegend wartet innerhalb von 24 Stunden auf die Preiseinschätzung Ihrer Agentur."),
        ["msg.valuation_result_ready"] = new(
            "وصلت آراء المكاتب العقارية في سعر عقارك. يمكنك الاطلاع عليها الآن.",
            "The real estate agencies' price opinions on your property have arrived. You can view them now.",
            "Die Preiseinschätzungen der Immobilienagenturen zu Ihrer Immobilie sind da. Sie können sie jetzt ansehen."),
        ["msg.valuation_reminder_soon"] = new(
            "لم يكتمل تقييم عقارك بعد، وستنتهي المهلة المحددة (24 ساعة) خلال ساعات قليلة.",
            "Your property valuation is not complete yet, and the 24-hour window ends in a few hours.",
            "Die Bewertung Ihrer Immobilie ist noch nicht abgeschlossen, und die 24-Stunden-Frist endet in wenigen Stunden."),
        ["msg.listing_expiring_today"] = new(
            "ينتهي نشر إعلانك '{title}' اليوم. مدِّده للإبقاء عليه ظاهراً.",
            "Your listing '{title}' stops being published today. Extend it to keep it visible.",
            "Die Veröffentlichung Ihrer Anzeige '{title}' endet heute. Verlängern Sie sie, damit sie sichtbar bleibt."),
        ["msg.listing_expiring_days"] = new(
            "ينتهي نشر إعلانك '{title}' خلال {days} يوماً. مدِّده للإبقاء عليه ظاهراً.",
            "Your listing '{title}' stops being published in {days} days. Extend it to keep it visible.",
            "Die Veröffentlichung Ihrer Anzeige '{title}' endet in {days} Tagen. Verlängern Sie sie, damit sie sichtbar bleibt."),
        ["msg.listing_taken_down"] = new(
            "أوقفت الإدارة إعلانك '{title}' ولم يعد ظاهراً للعموم. السبب: {detail}",
            "An administrator took your listing '{title}' down and it is no longer public. Reason: {detail}",
            "Ein Administrator hat Ihre Anzeige '{title}' offline genommen, sie ist nicht mehr öffentlich. Grund: {detail}"),
        ["msg.listing_restored"] = new(
            "أعادت الإدارة نشر إعلانك '{title}' وهو ظاهر للعموم من جديد.",
            "An administrator restored your listing '{title}' and it is public again.",
            "Ein Administrator hat Ihre Anzeige '{title}' wiederhergestellt, sie ist wieder öffentlich."),
        ["msg.visit_cancelled_by_host"] = new(
            "أُلغي طلب زيارتك للعقار '{title}' لأن الإعلان لم يعد متاحاً. {detail}",
            "Your visit request for the property '{title}' was cancelled because the listing is no longer available. {detail}",
            "Ihre Besichtigungsanfrage für die Immobilie '{title}' wurde storniert, da die Anzeige nicht mehr verfügbar ist. {detail}"),
        ["msg.listing_expired"] = new(
            "انتهت مدة نشر إعلانك '{title}' ولم يعد ظاهراً في نتائج البحث. أمامك {days} يوماً لتمديده قبل حذفه.",
            "Your listing '{title}' is no longer published and no longer appears in search results. You have {days} days to extend it before it is deleted.",
            "Die Veröffentlichung Ihrer Anzeige '{title}' ist abgelaufen, sie erscheint nicht mehr in den Suchergebnissen. Sie haben {days} Tage, sie zu verlängern, bevor sie gelöscht wird."),

        // ---- details: property / visits ----
        ["detail.status_change"] = new("{from} → {to}", "{from} → {to}", "{from} → {to}"),
        ["detail.cold_rent"] = new(
            "الإيجار البارد: {from} → {to}", "Cold rent: {from} → {to}", "Kaltmiete: {from} → {to}"),
        ["detail.warm_rent"] = new(
            "الإيجار الشامل: {from} → {to}", "Warm rent: {from} → {to}", "Warmmiete: {from} → {to}"),
        ["detail.purchase_price"] = new(
            "سعر الشراء: {from} → {to}", "Purchase price: {from} → {to}", "Kaufpreis: {from} → {to}"),
        ["detail.review_added"] = new(
            "تم إضافة تقييم جديد ({rating}/5) لعقارك.",
            "A new review ({rating}/5) was added to your property.",
            "Ihre Immobilie hat eine neue Bewertung ({rating}/5) erhalten."),
        ["note.owner"] = new(" — ملاحظة المالك: {note}", " — Owner's note: {note}", " — Hinweis des Eigentümers: {note}"),
        ["note.decline_reason"] = new(" — سبب الرفض: {note}", " — Reason: {note}", " — Grund: {note}"),
        ["note.visitor"] = new(" — ملاحظة الزائر: {note}", " — Visitor's note: {note}", " — Hinweis des Besuchers: {note}"),
        ["visit.detail.requested"] = new(
            "{name} بتاريخ {at}.{note}", "{name} on {at}.{note}", "{name} am {at}.{note}"),
        ["visit.detail.confirmed"] = new(
            "موعد الزيارة بتاريخ {at}.{note}", "Visit on {at}.{note}", "Besichtigung am {at}.{note}"),
        ["visit.detail.declined"] = new(
            "طلب الزيارة بتاريخ {at}.{note}", "Visit request for {at}.{note}", "Besichtigungsanfrage für den {at}.{note}"),
        ["visit.detail.cancelled"] = new(
            "{name} — الموعد الملغى: {at}.", "{name} — cancelled time: {at}.", "{name} — stornierter Termin: {at}."),
        ["visit.detail.cancelled_listing_removed"] = new(
            "الموعد الملغى: {at}.", "Cancelled time: {at}.", "Stornierter Termin: {at}."),
        ["visit.detail.proposed"] = new(
            "الموعد الجديد المقترح: {at}.{note}", "Proposed new time: {at}.{note}", "Vorgeschlagener neuer Termin: {at}.{note}"),
        ["visit.detail.reschedule_accepted"] = new(
            "{name} — الموعد المؤكَّد: {at}.", "{name} — confirmed time: {at}.", "{name} — bestätigter Termin: {at}."),
        ["visit.detail.reschedule_declined"] = new(
            "{name} — الموعد المرفوض: {at}.", "{name} — declined time: {at}.", "{name} — abgelehnter Termin: {at}."),

        // ---- details: service marketplace ----
        ["service.detail.submitted"] = new(
            "طلب خدمة جديد ({number}) على عقار '{title}'.",
            "New service request ({number}) for the property '{title}'.",
            "Neue Serviceanfrage ({number}) für die Immobilie '{title}'."),
        ["service.detail.accepted"] = new(
            "تم قبول طلبك ({number}) من قِبل {provider}.",
            "Your request ({number}) was accepted by {provider}.",
            "Ihre Anfrage ({number}) wurde von {provider} angenommen."),
        ["service.detail.rejected"] = new(
            "تم رفض طلبك ({number}): {reason}",
            "Your request ({number}) was rejected: {reason}",
            "Ihre Anfrage ({number}) wurde abgelehnt: {reason}"),
        ["service.detail.scheduled"] = new(
            "تمت جدولة طلبك ({number}) بتاريخ {at}.",
            "Your request ({number}) was scheduled for {at}.",
            "Ihre Anfrage ({number}) wurde für den {at} terminiert."),
        ["service.detail.started"] = new(
            "بدأ المزوّد تنفيذ طلبك ({number}). ستصلك رسالة عند اكتماله.",
            "The provider has started working on your request ({number}). You will be notified when it is completed.",
            "Der Anbieter hat mit der Bearbeitung Ihrer Anfrage ({number}) begonnen. Sie werden benachrichtigt, sobald sie abgeschlossen ist."),
        ["service.detail.completed"] = new(
            "أعلن المزوّد إتمام طلبك ({number}). أكّد لنا إن كانت الخدمة قد تمّت فعلًا، ثم قيّمها.",
            "The provider marked your request ({number}) as completed. Please confirm it was done, then rate the service.",
            "Der Anbieter hat Ihre Anfrage ({number}) als erledigt gemeldet. Bitte bestätigen Sie das und bewerten Sie den Service."),
        ["service.detail.not_completed"] = new(
            "أعلن المزوّد أن طلبك ({number}) لم يتم. أخبرنا بسببك من جهتك ليساعدنا ذلك على تحسين الخدمات.",
            "The provider marked your request ({number}) as not completed. Please tell us why from your side; it helps us improve the services.",
            "Der Anbieter hat Ihre Anfrage ({number}) als nicht erledigt gemeldet. Bitte nennen Sie uns Ihren Grund; das hilft uns, die Services zu verbessern."),
        ["service.detail.inquiry"] = new(
            "استفسار جديد ({number}) عن خدمتك على عقار '{title}'. ردّ عليه من صفحة الطلبات.",
            "New inquiry ({number}) about your service for the property '{title}'. Answer it from the requests page.",
            "Neue Anfrage ({number}) zu Ihrem Service für die Immobilie '{title}'. Antworten Sie über die Anfragenseite."),
        ["service.detail.message"] = new(
            "رسالة جديدة في الطلب ({number}).",
            "New message in the request ({number}).",
            "Neue Nachricht in der Anfrage ({number})."),
        ["service.detail.confirm_reminder"] = new(
            "لم تؤكد طلبك ({number}) بعد. إن أصبحت جاهزًا افتح المحادثة واضغط «تأكيد الطلب»، وإلا فلا يلزمك شيء.",
            "You have not confirmed your request ({number}) yet. When you are ready, open the conversation and press \"Confirm request\"; otherwise you do not need to do anything.",
            "Sie haben Ihre Anfrage ({number}) noch nicht bestätigt. Öffnen Sie die Unterhaltung und tippen Sie auf \"Anfrage bestätigen\", wenn Sie bereit sind; sonst müssen Sie nichts tun."),
        ["service.detail.expired"] = new(
            "أُغلق الطلب ({number}) تلقائيًا لعدم وجود أي تواصل منذ شهر. المحادثة محفوظة ويمكنك البدء من جديد.",
            "The request ({number}) was closed automatically after a month without contact. The conversation is kept and you can start again.",
            "Die Anfrage ({number}) wurde nach einem Monat ohne Kontakt automatisch geschlossen. Die Unterhaltung bleibt erhalten, Sie können neu beginnen."),
        ["service.detail.cancelled"] = new(
            "تم إلغاء طلب الخدمة ({number}).",
            "The service request ({number}) was cancelled.",
            "Die Serviceanfrage ({number}) wurde storniert."),
        ["service.detail.review_added"] = new(
            "تم إضافة تقييم جديد ({rating}/5) لطلب الخدمة ({number}).",
            "A new review ({rating}/5) was added for the service request ({number}).",
            "Für die Serviceanfrage ({number}) wurde eine neue Bewertung ({rating}/5) abgegeben."),

        // ---- service provider onboarding and management ----
        ["msg.provider_application_info_requested"] = new(
            "طلب انضمامك كمزوّد خدمة ({ref}) يحتاج إلى معلومات إضافية: {message}",
            "Your service provider application ({ref}) needs more information: {message}",
            "Ihre Bewerbung als Dienstleister ({ref}) benötigt weitere Angaben: {message}"),
        ["msg.provider_application_approved"] = new(
            "تم اعتمادك مزوّد خدمة في هدهد نيست (الطلب {ref}). يمكنك الآن إضافة خدماتك من لوحة المزوّد.",
            "You are now an approved HudhudNest service provider (application {ref}). You can add your services from the provider dashboard.",
            "Sie sind jetzt ein zugelassener HudhudNest-Dienstleister (Bewerbung {ref}). Sie können Ihre Leistungen im Anbieter-Bereich anlegen."),
        ["msg.provider_application_rejected"] = new(
            "تم رفض طلب انضمامك كمزوّد خدمة ({ref}). السبب: {reason}",
            "Your service provider application ({ref}) was rejected. Reason: {reason}",
            "Ihre Bewerbung als Dienstleister ({ref}) wurde abgelehnt. Grund: {reason}"),
        ["msg.provider_suspended"] = new(
            "تم إيقاف ملف مزوّد الخدمة '{name}' مؤقتًا، ولن يظهر للعملاء أو يستقبل طلبات جديدة. السبب: {reason}",
            "Your service provider profile '{name}' was suspended and will not be shown or receive new requests. Reason: {reason}",
            "Ihr Dienstleisterprofil '{name}' wurde ausgesetzt und wird nicht angezeigt und erhält keine neuen Anfragen. Grund: {reason}"),
        ["msg.provider_reactivated"] = new(
            "أُعيد تفعيل ملف مزوّد الخدمة '{name}'، وأصبحت خدماتك المعتمدة ظاهرة للعملاء مجددًا.",
            "Your service provider profile '{name}' is active again and your approved services are visible to customers.",
            "Ihr Dienstleisterprofil '{name}' ist wieder aktiv und Ihre zugelassenen Leistungen sind wieder sichtbar."),
        ["msg.provider_revoked"] = new(
            "تم إلغاء اعتماد '{name}' كمزوّد خدمة في هدهد نيست. السبب: {reason}",
            "The approval of '{name}' as a HudhudNest service provider was revoked. Reason: {reason}",
            "Die Zulassung von '{name}' als HudhudNest-Dienstleister wurde widerrufen. Grund: {reason}"),

        // ---- administrative decisions on an office ----
        ["msg.agency_approved"] = new(
            "وافقت الإدارة على مكتب '{name}'، ويمكن أن يظهر الآن في دليل المكاتب.",
            "Your office '{name}' was approved and can now appear in the office directory.",
            "Ihr Büro '{name}' wurde freigegeben und kann jetzt im Büroverzeichnis erscheinen."),
        ["msg.agency_rejected"] = new(
            "لم توافق الإدارة على مكتب '{name}'. السبب: {reason}",
            "Your office '{name}' was not approved. Reason: {reason}",
            "Ihr Büro '{name}' wurde nicht freigegeben. Grund: {reason}"),
        ["msg.agency_suspended"] = new(
            "علّقت الإدارة مكتب '{name}'، ولن يظهر المكتب ولا إعلاناته المرتبطة به للعامة. السبب: {reason}",
            "Your office '{name}' was suspended. The office and its linked listings are hidden from the public. Reason: {reason}",
            "Ihr Büro '{name}' wurde ausgesetzt. Das Büro und die verknüpften Anzeigen sind nicht öffentlich sichtbar. Grund: {reason}"),
        ["msg.agency_reactivated"] = new(
            "أنهت الإدارة تعليق مكتب '{name}'. لا تُنشر إعلاناته تلقائياً: راجعها وأعد نشر المناسب منها.",
            "The suspension of your office '{name}' has ended. Its listings are not published automatically: review them and publish again.",
            "Die Aussetzung Ihres Büros '{name}' wurde aufgehoben. Die Anzeigen werden nicht automatisch veröffentlicht: Prüfen und veröffentlichen Sie sie erneut."),

        // ---- investment discovery ----
        // The admin notice never names the person; the project's interest list does.
        ["msg.investment_interest_received"] = new(
            "اهتمام جديد بمشروع الاستثمار '{title}'. عدد المهتمين النشطين الآن: {count}.",
            "New interest in the investment project '{title}'. Active interested people now: {count}.",
            "Neues Interesse am Investitionsprojekt '{title}'. Aktuell interessierte Personen: {count}."),

        // QA Phase 25 (P25-D07): sent to people who follow the project; the update's own text stays on the project page.
        ["msg.investment_project_updated"] = new(
            "تحديث جديد على مشروع الاستثمار '{title}': {update}",
            "New update on the investment project '{title}': {update}",
            "Neues Update zum Investitionsprojekt '{title}': {update}"),

        // Audit D-02: what the administrator decided about an office's project. The reason is the administrator's own
        // words and travels as a literal.
        ["msg.investment_office_returned"] = new(
            "أُعيد مشروعكم الاستثماري '{title}' إلى المكتب للتعديل. السبب: {reason}",
            "Your investment project '{title}' was returned to your office for changes. Reason: {reason}",
            "Ihr Investitionsprojekt '{title}' wurde zur Überarbeitung an Ihr Büro zurückgegeben. Grund: {reason}"),
        ["msg.investment_office_approved"] = new(
            "اعتُمد مشروعكم الاستثماري '{title}' من الإدارة.",
            "Your investment project '{title}' was approved by the administrators.",
            "Ihr Investitionsprojekt '{title}' wurde von der Verwaltung freigegeben."),
        ["msg.investment_office_published"] = new(
            "نُشر مشروعكم الاستثماري '{title}' وأصبح ظاهرًا في صفحات الاستثمار.",
            "Your investment project '{title}' is now live on the investment pages.",
            "Ihr Investitionsprojekt '{title}' ist jetzt auf den Investitionsseiten sichtbar."),
        ["msg.founding_office_granted"] = new(
            "منحت الإدارة مكتبكم «{office}» شارة «مكتب مؤسس». تظهر الآن بجانب اسم المكتب.",
            "The administrators granted your office \"{office}\" the Founding Office badge. It now appears next to your office name.",
            "Die Verwaltung hat Ihrem Büro „{office}“ das Abzeichen „Gründungsbüro“ verliehen. Es erscheint jetzt neben dem Namen Ihres Büros."),
        ["msg.founding_office_revoked"] = new(
            "سُحبت شارة «مكتب مؤسس» من مكتبكم «{office}». مكتبكم وإعلاناتكم وتقييماتكم كما هي. للاستفسار تواصلوا مع الإدارة.",
            "The Founding Office badge was withdrawn from your office \"{office}\". Your office, listings and ratings are unchanged. Contact the team with any questions.",
            "Das Abzeichen „Gründungsbüro“ wurde Ihrem Büro „{office}“ entzogen. Ihr Büro, Ihre Anzeigen und Bewertungen bleiben unverändert. Bei Fragen wenden Sie sich an das Team."),

        // A new buy/rent request for the office. No personal data of the visitor and no place name (place names have no
        // per-language form here): only the kind and the reference, which the office dashboard resolves.
        ["msg.lead_received"] = new(
            "وصل مكتبكم «{office}» طلب جديد ({kind}). الرقم المرجعي: {ref}. افتحوا الطلب من لوحة المكتب للتواصل مع صاحبه.",
            "Your office \"{office}\" received a new request ({kind}). Reference: {ref}. Open it in the office dashboard to contact the requester.",
            "Ihr Büro „{office}“ hat eine neue Anfrage ({kind}) erhalten. Referenz: {ref}. Öffnen Sie sie im Büro-Dashboard, um den Anfragenden zu kontaktieren."),
        ["msg.lead_unassigned"] = new(
            "طلب جديد ({kind}) برقم {ref} لم يجد أي مكتب مناسب. افتحه من لوحة الإدارة لإعادة توزيعه بعد إضافة مكتب مناسب.",
            "A new request ({kind}) with reference {ref} found no eligible office. Open it in the admin panel to redistribute it once a suitable office is available.",
            "Eine neue Anfrage ({kind}) mit der Referenz {ref} hat kein passendes Büro gefunden. Öffnen Sie sie im Admin-Bereich, um sie zu verteilen, sobald ein passendes Büro verfügbar ist."),
        ["msg.listing_interest"] = new(
            "هناك اهتمام جديد بإعلانك «{title}». سيُوجَّه الطلب إلى مكاتب عقارية مناسبة في المنطقة لمتابعته، ولا تُشارَك بيانات الطالب معك.",
            "There is new interest in your listing “{title}”. The request is passed on to suitable real-estate offices in the area to follow up; the requester's details are not shared with you.",
            "Es gibt neues Interesse an Ihrer Anzeige „{title}“. Die Anfrage wird zur Bearbeitung an passende Immobilienbüros der Region weitergeleitet; die Daten des Anfragenden werden nicht an Sie weitergegeben."),
        ["msg.lead_escalated_added"] = new(
            "الطلب ({kind}) {ref} لم يفتحه أي مكتب خلال {hours} ساعة، فأُضيفت مكاتب مؤهلة جديدة له. تابعه من لوحة الإدارة.",
            "Request ({kind}) {ref} was not opened by any office within {hours} hours, so new qualified offices were added. Follow it in the admin panel.",
            "Die Anfrage ({kind}) {ref} wurde innerhalb von {hours} Stunden von keinem Büro geöffnet; es wurden neue passende Büros hinzugefügt. Verfolgen Sie sie im Admin-Bereich."),
        ["msg.lead_escalated_none"] = new(
            "الطلب ({kind}) {ref} لم يفتحه أي مكتب خلال {hours} ساعة، ولم يوجد مكتب مؤهل آخر في منطقته. بقي مفتوحًا؛ أضف مكتبًا مناسبًا أو وزّعه يدويًا من لوحة الإدارة.",
            "Request ({kind}) {ref} was not opened by any office within {hours} hours and no further eligible office exists in its area. It stays open; add a suitable office or distribute it manually in the admin panel.",
            "Die Anfrage ({kind}) {ref} wurde innerhalb von {hours} Stunden von keinem Büro geöffnet, und in ihrer Region gibt es kein weiteres passendes Büro. Sie bleibt offen; fügen Sie im Admin-Bereich ein passendes Büro hinzu oder verteilen Sie sie manuell."),
        ["msg.lead_escalated_limit"] = new(
            "الطلب ({kind}) {ref} لم يفتحه أي مكتب خلال {hours} ساعة، وقد بلغ أقصى عدد مكاتب مسموح له. راجعه من لوحة الإدارة.",
            "Request ({kind}) {ref} was not opened by any office within {hours} hours and has reached the most offices allowed. Review it in the admin panel.",
            "Die Anfrage ({kind}) {ref} wurde innerhalb von {hours} Stunden von keinem Büro geöffnet und hat die zulässige Höchstzahl an Büros erreicht. Prüfen Sie sie im Admin-Bereich."),
        ["msg.lead_unhandled"] = new(
            "الطلب ({kind}) {ref} لم يسجّل أي مكتب تواصلًا مع صاحبه منذ {days} أيام عمل. افتحه من لوحة الإدارة وراجع المكاتب المرتبطة به.",
            "No office has reported contact with the requester of ({kind}) {ref} for {days} working days. Open it in the admin panel and review the offices on it.",
            "Seit {days} Arbeitstagen hat kein Büro einen Kontakt zur anfragenden Person ({kind}) {ref} gemeldet. Öffnen Sie sie im Admin-Bereich und prüfen Sie die zugeordneten Büros."),
        ["msg.lead_response_overdue"] = new(
            "تجاوز الطلب ({kind}) {ref} الموعد المستهدف للرد ({days} أيام عمل) دون تواصل مسجّل. يحتاج تدخلًا من الإدارة؛ لن يُغلق تلقائيًا.",
            "Request ({kind}) {ref} passed its response target ({days} working days) with no contact recorded. It needs the administrator's attention; it will not close by itself.",
            "Die Anfrage ({kind}) {ref} hat ihr Antwortziel ({days} Arbeitstage) ohne erfassten Kontakt überschritten. Sie braucht die Aufmerksamkeit der Administration; sie wird nicht automatisch geschlossen."),
        ["msg.lead_still_following"] = new(
            "ما زلنا نتابع طلبك ({ref})، ونسعى إلى مساعدتك في الحصول على رد في أقرب وقت ممكن.",
            "We are still following your request ({ref}) and are working to help you get a reply as soon as possible.",
            "Wir verfolgen Ihre Anfrage ({ref}) weiterhin und bemühen uns, Ihnen so bald wie möglich zu einer Antwort zu verhelfen."),
        ["msg.lead_confirm_completion"] = new(
            "أبلغنا أحد المكاتب بأنه أنجز طلبك ({ref}). هل تؤكد ذلك؟ افتح طلبك وأخبرنا إن كنت اتفقت فعلًا أو ما زلت تبحث. إن لم نسمع منك خلال {days} أيام نغلق الطلب بناءً على إفادة المكتب دون تأكيد منك.",
            "An office told us it completed your request ({ref}). Can you confirm? Open your request and tell us whether you agreed or are still searching. If we do not hear from you within {days} days we will close it on the office's word, without your confirmation.",
            "Ein Büro hat uns mitgeteilt, dass es Ihre Anfrage ({ref}) erledigt hat. Können Sie das bestätigen? Öffnen Sie Ihre Anfrage und sagen Sie uns, ob Sie sich geeinigt haben oder weiter suchen. Hören wir innerhalb von {days} Tagen nichts von Ihnen, schließen wir sie auf Aussage des Büros ohne Ihre Bestätigung."),
        ["msg.lead_closed_unconfirmed"] = new(
            "أُغلق طلبك ({ref}) بناءً على إفادة المكتب، دون تأكيد منك. إن كنت ما زلت تبحث فتواصل معنا أو أرسل طلبًا جديدًا.",
            "Your request ({ref}) was closed on the office's word, without your confirmation. If you are still searching, contact us or send a new request.",
            "Ihre Anfrage ({ref}) wurde auf Aussage des Büros ohne Ihre Bestätigung geschlossen. Wenn Sie weiter suchen, kontaktieren Sie uns oder senden Sie eine neue Anfrage."),
        ["msg.lead_maybe_completed_elsewhere"] = new(
            "قد يكون الطلب ({ref}) قد أُنجز من خلال مكتب آخر. تأكد من حالته قبل متابعة التواصل مع العميل.",
            "Request ({ref}) may have been completed through another office. Check its status before contacting the customer again.",
            "Die Anfrage ({ref}) wurde möglicherweise über ein anderes Büro erledigt. Prüfen Sie den Status, bevor Sie die Kundschaft erneut kontaktieren."),
        ["msg.lead_closed_for_office"] = new(
            "أُغلق الطلب ({ref}). لا يلزم أي إجراء إضافي.",
            "Request ({ref}) was closed. No further action is needed.",
            "Die Anfrage ({ref}) wurde geschlossen. Es ist nichts weiter zu tun."),
        ["msg.lead_customer_feedback"] = new(
            "أبلغ صاحب الطلب ({ref}) بأن التواصل الذي وصله لم يناسبه. التفاصيل في سجل الطلب لدى الإدارة.",
            "The requester of ({ref}) said the contact they received was not suitable. Details are in the request's history in the admin panel.",
            "Die anfragende Person von ({ref}) hat gemeldet, dass der erhaltene Kontakt nicht passend war. Einzelheiten stehen im Verlauf der Anfrage im Admin-Bereich."),
        ["msg.lead_kind_buy"] = new("شراء", "purchase", "Kauf"),
        ["msg.lead_kind_rent"] = new("إيجار", "rent", "Miete"),

        // ---- contact form ----
        // Tells the admins a message arrived; the message itself is in the admin contact list.
        ["msg.contact_message_received"] = new(
            "رسالة اتصال جديدة من {name}. الموضوع: {subject}.",
            "New contact message from {name}. Subject: {subject}.",
            "Neue Kontaktnachricht von {name}. Betreff: {subject}."),

        ["msg.contact_message_no_subject"] = new("بلا موضوع", "no subject", "ohne Betreff"),

        // ---- plans and listing fees (manual settlement) ----
        ["generic.plan_free"] = new("المجانية", "Free", "Kostenlos"),
        ["generic.plan_basic"] = new("الأساسية", "Basic", "Basic"),
        ["generic.plan_premium"] = new("بريميوم", "Premium", "Premium"),
        ["generic.plan_elite"] = new("النخبة", "Elite", "Elite"),
        ["generic.fee_extension"] = new("تمديد", "extension", "Verlängerung"),
        ["generic.fee_featured"] = new("تمييز", "featured placement", "Hervorhebung"),

        ["msg.plan_request_approved"] = new(
            "تم اعتماد طلبك: خطة {plan} مفعّلة حتى {until}.",
            "Your request was approved: the {plan} plan is active until {until}.",
            "Ihre Anfrage wurde bestätigt: Der Tarif {plan} ist bis {until} aktiv."),
        ["msg.plan_request_rejected"] = new(
            "لم نتمكن من اعتماد طلب خطة {plan} لأن الدفع لم يصلنا. تواصل معنا إن كنت قد دفعت.",
            "We could not approve your {plan} plan request because we did not receive the payment. Contact us if you have paid.",
            "Wir konnten Ihre Anfrage für den Tarif {plan} nicht bestätigen, da die Zahlung nicht eingegangen ist. Kontaktieren Sie uns, falls Sie bezahlt haben."),
        ["msg.plan_request_rejected_reason"] = new(
            "لم نتمكن من اعتماد طلب خطة {plan}. السبب: {reason}",
            "We could not approve your {plan} plan request. Reason: {reason}",
            "Wir konnten Ihre Anfrage für den Tarif {plan} nicht bestätigen. Grund: {reason}"),
        ["msg.listing_fee_confirmed_extension"] = new(
            "تم تأكيد دفع رسوم تمديد إعلان «{title}». ينتهي نشره الآن في {until}.",
            "Your extension fee for \"{title}\" was confirmed. It is now published until {until}.",
            "Ihre Verlängerungsgebühr für „{title}“ wurde bestätigt. Die Anzeige läuft jetzt bis {until}."),
        ["msg.listing_fee_confirmed_featured"] = new(
            "تم تأكيد دفع رسوم تمييز إعلان «{title}». هو مميّز حتى {until}.",
            "Your featured-placement fee for \"{title}\" was confirmed. It is featured until {until}.",
            "Ihre Gebühr für die Hervorhebung von „{title}“ wurde bestätigt. Die Anzeige ist bis {until} hervorgehoben."),
        ["msg.listing_fee_rejected"] = new(
            "لم يُؤكَّد دفع رسوم {kind} إعلان «{title}» ولم يتغير الإعلان. تواصل معنا إن كنت قد دفعت.",
            "The {kind} fee for \"{title}\" was not confirmed and the listing is unchanged. Contact us if you have paid.",
            "Die Gebühr für {kind} von „{title}“ wurde nicht bestätigt, die Anzeige blieb unverändert. Kontaktieren Sie uns, falls Sie bezahlt haben."),
        ["msg.listing_fee_rejected_reason"] = new(
            "لم يُؤكَّد دفع رسوم {kind} إعلان «{title}». السبب: {reason}",
            "The {kind} fee for \"{title}\" was not confirmed. Reason: {reason}",
            "Die Gebühr für {kind} von „{title}“ wurde nicht bestätigt. Grund: {reason}"),
        ["msg.extra_listing_approved"] = new(
            "تم تأكيد دفع رسوم الإعلان الإضافي. يمكنك الآن إضافة إعلان واحد جديد من صفحة «إعلاناتي».",
            "Your payment for one more listing was confirmed. You can now add one new listing from My listings.",
            "Ihre Zahlung für eine weitere Anzeige wurde bestätigt. Sie können jetzt unter „Meine Anzeigen“ eine neue Anzeige hinzufügen."),
        ["msg.extra_listing_rejected"] = new(
            "لم يُؤكَّد دفع رسوم الإعلان الإضافي ولم يُضف أي إعلان. تواصل معنا إن كنت قد دفعت.",
            "Your payment for one more listing was not confirmed and no listing was added. Contact us if you have paid.",
            "Ihre Zahlung für eine weitere Anzeige wurde nicht bestätigt, es wurde keine Anzeige hinzugefügt. Kontaktieren Sie uns, falls Sie bezahlt haben."),
        ["msg.extra_listing_rejected_reason"] = new(
            "لم يُؤكَّد دفع رسوم الإعلان الإضافي. السبب: {reason}",
            "Your payment for one more listing was not confirmed. Reason: {reason}",
            "Ihre Zahlung für eine weitere Anzeige wurde nicht bestätigt. Grund: {reason}"),
        ["msg.plan_expiring_soon"] = new(
            "ينتهي اشتراكك في خطة {plan} في {until}. بعد ذلك يعود حد الإعلانات إلى حد الخطة المجانية وتبقى إعلاناتك القائمة كما هي. اطلب التجديد من صفحة الأسعار.",
            "Your {plan} plan ends on {until}. After that your listing limit goes back to the free plan's and your existing listings stay as they are. Request a renewal on the pricing page.",
            "Ihr Tarif {plan} endet am {until}. Danach gilt wieder das Anzeigenlimit des kostenlosen Tarifs, bestehende Anzeigen bleiben unverändert. Beantragen Sie die Verlängerung auf der Preisseite."),
        ["msg.plan_expired"] = new(
            "انتهى اشتراكك في خطة {plan}. عاد حد الإعلانات إلى حد الخطة المجانية وتبقى إعلاناتك القائمة كما هي. اطلب التجديد من صفحة الأسعار.",
            "Your {plan} plan has ended. Your listing limit is back to the free plan's and your existing listings stay as they are. Request a renewal on the pricing page.",
            "Ihr Tarif {plan} ist abgelaufen. Das Anzeigenlimit entspricht wieder dem kostenlosen Tarif, bestehende Anzeigen bleiben unverändert. Beantragen Sie die Verlängerung auf der Preisseite."),

        // ---- online payments ----
        ["msg.payment_succeeded"] = new(
            "تم تأكيد دفعتك {amount} {currency} (طلب {order}). تم تفعيل ما اشتريته.",
            "Your payment of {amount} {currency} (order {order}) was confirmed. What you bought is now active.",
            "Ihre Zahlung über {amount} {currency} (Bestellung {order}) wurde bestätigt. Ihr Kauf ist jetzt aktiv."),
        ["msg.payment_failed"] = new(
            "لم تنجح الدفعة (طلب {order}). لم يُخصم أي مبلغ ولم يتم تفعيل شيء. يمكنك المحاولة مرة أخرى.",
            "The payment (order {order}) did not go through. Nothing was charged and nothing was activated. You can try again.",
            "Die Zahlung (Bestellung {order}) wurde nicht ausgeführt. Es wurde nichts abgebucht und nichts aktiviert. Sie können es erneut versuchen."),
        ["msg.payment_pending"] = new(
            "دفعتك (طلب {order}) قيد المعالجة لدى مزوّد الدفع ولم تُؤكَّد بعد. سنخبرك فور التأكيد، ولا حاجة لإعادة الدفع.",
            "Your payment (order {order}) is still being processed by the provider and is not confirmed yet. We will tell you as soon as it is. Do not pay again.",
            "Ihre Zahlung (Bestellung {order}) wird noch vom Zahlungsanbieter verarbeitet und ist noch nicht bestätigt. Wir melden uns, sobald sie bestätigt ist. Bitte nicht erneut zahlen."),
        ["msg.payment_refunded"] = new(
            "تم رد مبلغ {amount} {currency} (طلب {order}). قد يستغرق ظهوره في حسابك بعض الأيام.",
            "A refund of {amount} {currency} (order {order}) was completed. It can take a few days to show on your statement.",
            "Eine Erstattung über {amount} {currency} (Bestellung {order}) wurde ausgeführt. Sie kann einige Tage bis zur Gutschrift dauern."),
        ["msg.subscription_renewed"] = new(
            "تم تجديد اشتراكك في خطة {plan} حتى {until}.",
            "Your {plan} subscription was renewed until {until}.",
            "Ihr Abonnement {plan} wurde bis {until} verlängert."),
        ["msg.subscription_renewal_failed"] = new(
            "تعذّر تجديد اشتراكك في خطة {plan}. تبقى خطتك فعّالة حتى {until} ونحاول مجدداً. حدّث وسيلة الدفع أو جدّد يدوياً.",
            "We could not renew your {plan} subscription. Your plan stays active until {until} while we retry. Update your payment method or renew manually.",
            "Wir konnten Ihr Abonnement {plan} nicht verlängern. Ihr Tarif bleibt bis {until} aktiv, während wir es erneut versuchen. Aktualisieren Sie Ihre Zahlungsmethode oder verlängern Sie manuell."),
        ["msg.subscription_cancelled"] = new(
            "تم إلغاء تجديد اشتراكك في خطة {plan}. تبقى مزاياك حتى {until} ثم لا يُخصم منك شيء.",
            "Your {plan} subscription will not renew. You keep your benefits until {until} and are not charged again.",
            "Ihr Abonnement {plan} wird nicht verlängert. Sie behalten Ihre Vorteile bis {until} und es wird nichts mehr abgebucht."),
        ["msg.payment_delivery_failed"] = new(
            "دفعتك (طلب {order}) وصلت لكن تعذّر تنفيذ ما اشتريته: {reason}. فتحنا طلب استرداد كامل المبلغ وستتابعه الإدارة.",
            "Your payment (order {order}) arrived but what you bought could not be delivered: {reason}. We opened a full refund request and the team will follow it up.",
            "Ihre Zahlung (Bestellung {order}) ist eingegangen, der Kauf konnte aber nicht ausgeführt werden: {reason}. Wir haben eine vollständige Erstattung eröffnet; das Team kümmert sich darum."),
        ["msg.subscription_renewal_needs_approval"] = new(
            "ارتفع سعر خطة {plan} عمّا وافقت عليه، لذلك أوقفنا التجديد التلقائي. جدّد يدوياً أو وافق على السعر الجديد.",
            "The price of the {plan} plan rose above what you agreed to, so automatic renewal is paused. Renew manually or approve the new price.",
            "Der Preis des Tarifs {plan} liegt über dem, dem Sie zugestimmt haben; die automatische Verlängerung ist pausiert. Verlängern Sie manuell oder bestätigen Sie den neuen Preis."),

        // ---- listing reports (moderation) ----
        // Admin messages never name the reporter; reporter messages never name the reviewer or the action details.
        ["msg.listing_report_submitted"] = new(
            "بلاغ جديد ({ref}) عن الإعلان '{title}'. السبب: {reason}.",
            "New report ({ref}) about the listing '{title}'. Reason: {reason}.",
            "Neue Meldung ({ref}) zum Inserat '{title}'. Grund: {reason}."),
        ["msg.listing_report_submitted_urgent"] = new(
            "بلاغ بأولوية عالية ({ref}) عن الإعلان '{title}'. السبب: {reason}. يُرجى مراجعته قريبًا.",
            "High-priority report ({ref}) about the listing '{title}'. Reason: {reason}. Please review it soon.",
            "Meldung mit hoher Priorität ({ref}) zum Inserat '{title}'. Grund: {reason}. Bitte zeitnah prüfen."),
        ["msg.listing_report_submitted_details"] = new(
            "بلاغ جديد ({ref}) عن الإعلان '{title}'. السبب: {reason}. رسالة المبلّغ: «{details}»",
            "New report ({ref}) about the listing '{title}'. Reason: {reason}. Reporter's message: \"{details}\"",
            "Neue Meldung ({ref}) zum Inserat '{title}'. Grund: {reason}. Nachricht der meldenden Person: „{details}“"),
        ["msg.listing_report_submitted_urgent_details"] = new(
            "بلاغ بأولوية عالية ({ref}) عن الإعلان '{title}'. السبب: {reason}. رسالة المبلّغ: «{details}»",
            "High-priority report ({ref}) about the listing '{title}'. Reason: {reason}. Reporter's message: \"{details}\"",
            "Meldung mit hoher Priorität ({ref}) zum Inserat '{title}'. Grund: {reason}. Nachricht der meldenden Person: „{details}“"),
        ["msg.listing_report_reporter_responded"] = new(
            "ردّ المبلّغ على سؤال الإدارة في البلاغ ({ref}) عن الإعلان '{title}': «{message}»",
            "The reporter answered the team's question on report ({ref}) about the listing '{title}': \"{message}\"",
            "Die meldende Person hat die Rückfrage zur Meldung ({ref}) zum Inserat '{title}' beantwortet: „{message}“"),
        ["msg.listing_report_info_requested"] = new(
            "تحتاج الإدارة إلى معلومات إضافية حول بلاغك ({ref}) عن الإعلان '{title}': {message}",
            "The HudhudNest team needs more information about your report ({ref}) on the listing '{title}': {message}",
            "Das HudhudNest-Team benötigt weitere Angaben zu Ihrer Meldung ({ref}) zum Inserat '{title}': {message}"),
        ["msg.listing_report_closed_action"] = new(
            "شكرًا لك. راجعنا بلاغك ({ref}) عن الإعلان '{title}' واتخذنا الإجراء المناسب.",
            "Thank you. We reviewed your report ({ref}) on the listing '{title}' and took appropriate action.",
            "Vielen Dank. Wir haben Ihre Meldung ({ref}) zum Inserat '{title}' geprüft und angemessene Maßnahmen ergriffen."),
        ["msg.listing_report_closed_no_violation"] = new(
            "شكرًا لك. راجعنا بلاغك ({ref}) عن الإعلان '{title}' ولم نجد مخالفة لسياسات المنصة بناءً على المعلومات المتاحة.",
            "Thank you. We reviewed your report ({ref}) on the listing '{title}' and found no violation of our policies based on the information available.",
            "Vielen Dank. Wir haben Ihre Meldung ({ref}) zum Inserat '{title}' geprüft und auf Grundlage der verfügbaren Informationen keinen Verstoß gegen unsere Richtlinien festgestellt."),
        ["report.reason.Fraud"] = new("احتيال أو محاولة نصب", "Fraud or scam attempt", "Betrug oder Betrugsversuch"),
        ["report.reason.IncorrectDetails"] = new("معلومات عقارية غير صحيحة", "Incorrect property details", "Falsche Angaben zur Immobilie"),
        ["report.reason.FakeListing"] = new("عقار غير موجود أو إعلان وهمي", "Property does not exist / fake listing", "Immobilie existiert nicht / Fake-Inserat"),
        ["report.reason.MisleadingPrice"] = new("سعر مضلل أو معلومات مالية غير صحيحة", "Misleading price or financial details", "Irreführender Preis oder falsche Finanzangaben"),
        ["report.reason.FakePhotos"] = new("صور مزيفة أو لا تخص العقار", "Fake photos or photos of another property", "Gefälschte Fotos oder Fotos einer anderen Immobilie"),
        ["report.reason.CopyrightViolation"] = new("استخدام صور أو محتوى دون حق", "Photos or content used without permission", "Fotos oder Inhalte ohne Berechtigung verwendet"),
        ["report.reason.Duplicate"] = new("إعلان مكرر", "Duplicate listing", "Doppeltes Inserat"),
        ["report.reason.NoLongerAvailable"] = new("العقار مباع أو مؤجر أو لم يعد متاحًا", "Already sold, rented or no longer available", "Bereits verkauft, vermietet oder nicht mehr verfügbar"),
        ["report.reason.MisleadingContact"] = new("بيانات اتصال مضللة أو غير صحيحة", "Misleading or wrong contact details", "Irreführende oder falsche Kontaktdaten"),
        ["report.reason.Impersonation"] = new("انتحال شخصية مالك أو مكتب عقاري", "Impersonating an owner or agency", "Identitätsmissbrauch eines Eigentümers oder Maklerbüros"),
        ["report.reason.IllegalContent"] = new("محتوى مخالف للقوانين أو سياسات المنصة", "Illegal content or against platform policies", "Rechtswidriger Inhalt oder Verstoß gegen Plattformrichtlinien"),
        ["report.reason.OffensiveContent"] = new("تمييز أو إساءة أو محتوى غير لائق", "Discrimination, abuse or inappropriate content", "Diskriminierung, Beleidigung oder unangemessener Inhalt"),
        ["report.reason.OffPlatformPayment"] = new("محاولة تحويل التعامل إلى نشاط احتيالي خارج المنصة", "Pushing the deal off the platform for fraud", "Versuch, das Geschäft betrügerisch außerhalb der Plattform abzuwickeln"),
        ["report.reason.Other"] = new("مشكلة أخرى", "Another problem", "Anderes Problem"),

        // ---- details: short stay ----
        ["shortstay.detail.requested"] = new(
            "طلب حجز جديد لـ '{title}' من {from} إلى {to}.",
            "New booking request for '{title}' from {from} to {to}.",
            "Neue Buchungsanfrage für '{title}' vom {from} bis {to}."),
        ["shortstay.detail.approved"] = new(
            "تمت الموافقة على حجزك لـ '{title}'.",
            "Your booking for '{title}' was approved.",
            "Ihre Buchung für '{title}' wurde genehmigt."),
        ["shortstay.detail.other_booking_taken"] = new(
            "للأسف تم قبول حجز آخر لنفس التواريخ في '{title}'.",
            "Unfortunately, another booking for the same dates at '{title}' was accepted.",
            "Leider wurde für '{title}' eine andere Buchung für dieselben Termine angenommen."),
        ["shortstay.detail.confirmed"] = new(
            "تم تأكيد حجزك لـ '{title}'.",
            "Your booking for '{title}' was confirmed.",
            "Ihre Buchung für '{title}' wurde bestätigt."),
        ["shortstay.detail.rejected"] = new(
            "تم رفض حجزك لـ '{title}'.",
            "Your booking for '{title}' was rejected.",
            "Ihre Buchung für '{title}' wurde abgelehnt."),
        ["shortstay.detail.cancelled_by_guest"] = new(
            "ألغى الضيف حجزه لـ '{title}'.",
            "The guest cancelled their booking for '{title}'.",
            "Der Gast hat seine Buchung für '{title}' storniert."),
        ["shortstay.detail.expired_guest"] = new(
            "انتهت مهلة طلب حجزك لـ '{title}' دون تأكيد، وأُلغي الحجز تلقائياً.",
            "Your booking request for '{title}' was not confirmed in time and has expired.",
            "Ihre Buchungsanfrage für '{title}' wurde nicht rechtzeitig bestätigt und ist abgelaufen."),
        ["shortstay.detail.expired_host"] = new(
            "انتهت مهلة طلب حجز لإعلانك '{title}' دون تأكيد، وأُلغي الحجز تلقائياً.",
            "A booking request for your listing '{title}' was not confirmed in time and has expired.",
            "Eine Buchungsanfrage für Ihre Anzeige '{title}' wurde nicht rechtzeitig bestätigt und ist abgelaufen."),
        ["shortstay.detail.listing_restored"] = new(
            "أعادت الإدارة نشر إعلانك '{title}'.",
            "Your listing '{title}' was restored by the administrators.",
            "Ihre Anzeige '{title}' wurde von der Verwaltung wiederhergestellt."),
        ["shortstay.detail.booking_message"] = new(
            "رسالة جديدة من {name} بخصوص الحجز في '{title}'.",
            "New message from {name} about the booking at '{title}'.",
            "Neue Nachricht von {name} zur Buchung bei '{title}'."),
        ["shortstay.detail.review_added"] = new(
            "حصل إعلانك '{title}' على تقييم جديد.",
            "Your listing '{title}' received a new review.",
            "Ihre Anzeige '{title}' hat eine neue Bewertung erhalten."),
    };

    /// <summary>Every key, for tests that prove all four languages are filled in.</summary>
    public static IReadOnlyCollection<string> Keys => Entries.Keys;

    /// <summary>The keys that have a Turkish wording, for tests that prove none is missing.</summary>
    public static IReadOnlyCollection<string> TurkishKeys => TurkishEntries.Keys;

    public static bool TryGetTemplate(string key, string language, out string template)
    {
        template = string.Empty;
        if (!Entries.TryGetValue(key, out var entry))
        {
            return false;
        }

        var candidate = language switch
        {
            SupportedPreferences.German => entry.De,
            SupportedPreferences.English => entry.En,
            SupportedPreferences.Turkish => TurkishEntries.GetValueOrDefault(key),
            _ => entry.Ar,
        };

        // A blank translation is a gap, not a translation: fall back rather than show nothing.
        template = !string.IsNullOrWhiteSpace(candidate)
            ? candidate
            : !string.IsNullOrWhiteSpace(entry.En) ? entry.En : entry.Ar;
        return true;
    }

    public static string Render(NotificationText text, string language)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Key is null)
        {
            return text.Literal ?? string.Empty;
        }

        if (!TryGetTemplate(text.Key, language, out var template))
        {
            // An unknown key is a programming error; show nothing technical to the user.
            return text.Literal ?? string.Empty;
        }

        return Fill(template, text.Args, language);
    }

    /// <summary>Single left-to-right pass: values are copied, never re-scanned for placeholders.</summary>
    private static string Fill(string template, IReadOnlyDictionary<string, object?> args, string language)
    {
        var sb = new StringBuilder(template.Length + 32);
        var i = 0;
        while (i < template.Length)
        {
            var c = template[i];
            if (c == '{')
            {
                var close = template.IndexOf('}', i + 1);
                if (close > i)
                {
                    var name = template.Substring(i + 1, close - i - 1);
                    if (args.TryGetValue(name, out var value))
                    {
                        sb.Append(Format(value, language));
                        i = close + 1;
                        continue;
                    }
                }
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static string Format(object? value, string language) => value switch
    {
        null => string.Empty,
        NotificationText nested => Render(nested, language),
        string s => s,
        DateTime dt => dt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
        double d => d.ToString("0.0", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}

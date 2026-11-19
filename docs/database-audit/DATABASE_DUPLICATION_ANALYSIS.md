# DATABASE_DUPLICATION_ANALYSIS

جزء من المرحلة الأولى (البند 1.2). المصدر: المخطط المبني من 114 ترحيلًا + قراءة الكود الذي يكتب ويقرأ كل عمود. **لم يُدمج ولم يُحذف شيء.**

## التصنيف المستخدم

| الصنف | المعنى | الإجراء الافتراضي |
|---|---|---|
| **Duplicate Records** | نفس الكيان مسجل أكثر من مرة | يُكشف بالبيانات (Q13)، يُدمج فقط بموافقة وبحفظ المعرفات |
| **Intentional Denormalization** | نسخة مقصودة لأداء أو بساطة قراءة، لها كاتب واحد | تبقى، مع فحص انحراف |
| **Historical Snapshot** | قيمة لحظة حدث (عقد، دفع، بلاغ) يجب ألا تتغير | تبقى، ربطها بالقيمة الحالية خطأ |
| **Cached / Derived Data** | قيمة يمكن حسابها، محفوظة لسرعة القراءة | تبقى إن كانت مولّدة أو لها كاتب واحد |
| **Redundant Data** | نسخة بلا سبب، أو مصدران متنافسان للحقيقة | تُعالج بـ Expand-and-Contract |

## 1. تكرار الجداول

| الجداول | تبدو مكررة لأن | الحكم | السبب |
|---|---|---|---|
| `Governorates`/`Districts`/`Neighborhoods` ↔ `Locations` | شجرتان للمواقع، والجديدة تحمل `Legacy*Id` | **Redundant (انتقالي)** | مرحلة Expand من نظام المواقع الهجين (11-09). كتابة مزدوجة في `LocationLegacySync`. الإقامة القصيرة والمكاتب والبحث المحفوظ والاستثمار ما زالت على القديمة. تحتاج خطة Contract (DB-06) |
| `Transactions` ↔ `PaymentOrders`/`PaymentTransactions` | دفتران للمال | **ليس تكرارًا** | `Transactions` دفتر الرسوم القديم (تمييز، تمديد)، والمدفوعات الإلكترونية جديدة تكتب صف رسوم فيه عبر `FeeTransactionId`. جسر مقصود. تسمية `Transactions.BookingId` مضللة (DB-15) |
| `PropertyReviews`، `UserRatings`، `AgencyRatings`، `ServiceReviews`، `ShortStayReviews` | خمسة جداول تقييم | **ليس تكرارًا** | كل واحد لكيان مختلف بمعايير مختلفة (`UserRatings` ستة معايير، `AgencyRatings` أربعة، البقية درجة واحدة) ولكل منه شرط أهلية مختلف. التوحيد في جدول عام كان سيستبدل المفاتيح الأجنبية بنمط (Kind, Id) أضعف |
| `Messages`، `ServiceRequestMessages`، `AiMessages` | ثلاثة جداول رسائل | **ليس تكرارًا** | محادثة حول إعلان، محادثة داخل طلب خدمة، محادثة مع المساعد. سياسات احتفاظ وصلاحيات مختلفة |
| `AuditLogs`، `PaymentAuditLogs`، `*Events` (`AgencyVerificationEvents`، `ServiceProviderEvents`، `ListingReportEvents`، `LocationChanges`، `SocialPublicationStatusHistories`، `ServiceRequestStatusHistories`) | عدة سجلات تدقيق | **مقصود** | سجل عام للإدارة + سجلات مالية لا تُعدَّل (trigger) + تاريخ حالة لكل مسار عمل يُعرض للمستخدم. دمجها يخلط الاحتفاظ والصلاحيات |
| `MarketingEvents`، `GrowthEvents`، `PropertyShareEvents`، `PropertyAttributionEvents`، `ListingViewEvents`، `AgencyProfileEvents` | عدة جداول أحداث تحليلية | **تداخل جزئي، مقبول الآن** | `GrowthEvents` (11-01) دفتر عام بـ `Name`؛ الباقي أقدم ولكل منه شكل ومفاتيح خاصة ومسار كتابة ساخن (المشاهدات). المرشح الوحيد للدمج مستقبلًا: `MarketingEvents` في `GrowthEvents`. لا قيمة لذلك قبل وجود حركة حقيقية |
| `ConsentRecords`، `NewsletterConsentEvents`، `ValuationContactConsents` | ثلاثة جداول موافقة | **مقصود** | موافقة على سياسات الحساب، موافقة البريد التسويقي (لزائر بلا حساب، بالبريد المجزأ)، إذن مشاركة رقم مع مكتب في طلب تقييم بعينه. أغراض قانونية مختلفة |
| `PlanRequests` ↔ `PaymentSubscriptions` ↔ `UserAccounts.Plan*` | ثلاثة أماكن للخطة | **Denormalization مقصود + مخاطرة انحراف** | انظر القسم 2 و DB-08 |
| `Favorites` ↔ `InvestmentWatchlistItems` | قائمتا متابعة | **ليس تكرارًا** | إعلانات مقابل مشاريع استثمار |
| `HostVerificationRecords` | — | **غير مستخدم** | لا قارئ ولا كاتب في الكود (DB-10) |

**النتيجة:** لا يوجد جدولان يؤديان الوظيفة نفسها بأسماء مختلفة، باستثناء الشجرة الجغرافية المزدوجة وهي انتقالية بقرار.

## 2. تكرار الأعمدة

| العمود أو المجموعة | الموقع | الصنف | الحكم |
|---|---|---|---|
| الموقع بخمس صيغ (نص، نص أدنى، معرفات قديمة، `LocationId`، إحداثيات) | `Properties` | Redundant (انتقالي) + Derived | `GeoLocation` مولّد من الإحداثيات: سليم. النص الحر مقصود للقديم وغير المدرج. المعرفات القديمة مع `LocationId`: مصدران للحقيقة حتى يكتمل الانتقال (DB-06) |
| `SearchText` | `Properties`، `ShortStayListings` | Derived (عمود مولّد) | سليم، لا ينحرف |
| `GeoLocation` | `Properties`، `AgencyBranches` | Derived (مولّد) | سليم |
| `RemainingAmount` | `ShortStayBookings` | Derived | مقبول: CHECK يضمن أنه = الإجمالي − العربون |
| `IsDeleted`، `CreatedAt`، `UpdatedAt` | `Users` و`UserAccounts` (1:1) | Intentional | فصل Identity عن الملف الشخصي (D12 في 10-29). Q12 يقيس الانحراف |
| `PlanId`، `PlanStatus`، `PlanExpiresAt`، ... (8 أعمدة) | `UserAccounts` | Intentional Denormalization | نموذج قراءة للحصة؛ كاتبان فقط (`ActivatePlanByPayment`/`ByAdmin`). ينقصه فحص انحراف مع الاشتراك الفعال |
| `ViewsCount`، `FavoritesCount` | `Properties` | **Redundant، ميت** | المصدر الحقيقي `ListingViewCounters` وجدول `Favorites`. لا كود يكتبهما. قيمتهما 0 دائمًا حسب P18 |
| `AgentId` | `Properties` | **Redundant، ميت** | لا قارئ ولا كاتب؛ الدور تؤديه `AgencyId` و`AgencyBranchId` و`OwnerId` |
| `HasParkingSpace` و`ParkingCount` | `Properties` | Redundant جزئيًا | الأول مستخدم، الثاني ميت |
| `ListingOwnerId`، `ListingTitleSnapshot` | `ListingReports` | Historical Snapshot | سليم: البلاغ يسجل ما كان وقت البلاغ |
| سياسة الإلغاء وقواعد المنزل المنسوخة | `ShortStayBookings` | Historical Snapshot | سليم: شروط العقد وقت الحجز |
| `ExchangeRateUsed`، `AmountInUSD` | `Transactions` | Historical Snapshot | سليم |
| `ExchangeRateToUsd`، `TotalAmountUsd`، `PriceSource` | `PaymentOrders` | Historical Snapshot | سليم |
| `OldValue`/`NewValue` + `CurrencyCode`/`OldCurrencyCode` | `PropertyPriceHistories` | Historical Snapshot | سليم |
| `ShortStayListingId` | `ShortStayReviews` | Intentional | قابل للاشتقاق عبر 3 جداول، يُقرأ كثيرًا، له مفتاح أجنبي (10-29) |
| `ServiceProviderId` | `ServiceReviews` | Intentional | نفس السبب |
| `ViewCount` | `ListingViewCounters` | Cached | منفصل عمدًا عن الإعلان لتجنب تعارض التزامن على `xmin` |
| `RedeemedCount` | `Offers` | Cached | CHECK يمنعه من تجاوز الحد |
| `AverageRating`/عدادات المكاتب إن وجدت | `Agencies` | — | لم أجد أعمدة متوسطات مخزنة؛ تُحسب عند القراءة |
| العملة: `CurrencyCode` نص مقابل `CurrencyId` رقم | جداول متعددة | ليس تكرارًا بل عدم اتساق | DB-07 |
| `IX_Users_Email` و`IX_Users_Email_Lower` | `Users` | فهرس زائد (ليس عمودًا) | DB-14 |
| `NormalizedPhoneNumber` بجانب `PhoneNumber` المشفر و`PhoneNumberLookupHash` | `Users` | **Redundant + حساس** | الكود الجديد يتركه NULL ويمسحه بالـ backfill؛ يبقى ممتلئًا على الإنتاج حتى ذلك (DB-03) |

## 3. تكرار البيانات (السجلات)

**لا يمكن إثباته أو نفيه دون بيانات الإنتاج.** ما يمنعه المخطط اليوم، وما لا يمنعه:

| النوع | ما يمنعه المخطط (في الكود) | ما لا يمنعه | فحص |
|---|---|---|---|
| المستخدمون | بريد فريد (حساس وغير حساس لحالة الأحرف)، `PhoneNumberLookupHash` فريد، `NormalizedUserName` فريد | شخص واحد بحسابين (بريد لواحد وهاتف لآخر): لا يمكن منعه تقنيًا | Q13 |
| المكاتب | مكتب واحد حي لكل مالك (`OwnerUserId` فريد جزئي)، `Slug` فريد، `QrCode` فريد | مكتبان بنفس الاسم لمالكين مختلفين (قد يكون صحيحًا: فروع أو أسماء شائعة) | Q13 `agencies_same_name` |
| العقارات والإعلانات | لا شيء على مستوى المحتوى | نفس المالك ينشر نفس الإعلان مرتين؛ نفس العقار من مكتبين. حد الحصة في الكود يقلل الأثر | Q13 `same_owner_same_title_live_listings` |
| معلومات الاتصال | — | الهاتف في `Users` (مشفر)، واتساب في `UserAccounts` (مشفر)، `ContactInfo` نص حر، هاتف المكتب في `Agencies`. ليست نسخًا لنفس المعلومة بالضرورة: رقم المكتب غير رقم الموظف | لا يُوحَّد |
| المواقع | `Locations`: فريد على (الأب، النوع، المفتاح المطبع) للحي غير المؤرشف وغير المرفوض؛ فريد على (المزود، المعرف الخارجي) | الشجرة القديمة بلا تفرد على الاسم | المرحلة 2 |
| التقييمات | تقييم واحد لكل (مقيِّم، مقيَّم) في الجداول الخمسة؛ تقييم واحد لكل حجز وطلب خدمة | — | — |
| المفضلة | المفتاح الأساسي (المستخدم، الإعلان) | — | — |
| طلبات الزيارة | طلب مفتوح واحد لكل (إعلان، طالب) (فهرس جزئي، 10-30) | — | — |
| الاشتراكات والمدفوعات | اشتراك فعال واحد لكل مستخدم؛ أمر واحد لكل (مستخدم، مفتاح عدم التكرار)؛ معاملة واحدة لكل مرجع مزود؛ webhook واحد لكل حدث مزود | — | — |

## 4. ما لا يجب "تطبيعه" (رأي نقدي)

التطبيع ليس هدفًا. إزالة أي من هذه خطأ:

1. **اللقطات التاريخية** (البلاغات، الحجوزات، المعاملات، أوامر الدفع، تاريخ الأسعار): ربطها بالقيمة الحالية يغير الماضي، ويفسد أي نزاع مالي أو قانوني.
2. **الأعمدة المولّدة** (`SearchText`، `GeoLocation`): مشتقة لكن القاعدة نفسها تضمن تطابقها. حذفها يعني حسابها في كل استعلام بحث.
3. **`ListingViewCounters` منفصلًا عن الإعلان:** دمجه يعيد تعارضات التزامن على كل مشاهدة.
4. **`Users` و`UserAccounts`:** دمجهما يربط ملف المستخدم بمكتبة Identity، ويعقد إخفاء الهوية عند حذف الحساب.
5. **جداول التقييم الخمسة وجداول الموافقة الثلاثة:** معانٍ تجارية وقانونية مختلفة، وتوحيدها يضعف المفاتيح الأجنبية.

## 5. ما يستحق المعالجة لاحقًا (بالترتيب، وكله Expand-and-Contract)

1. **إكمال انتقال المواقع** (DB-06): نقل بقية الجداول إلى `LocationId`، ثم جعل الشجرة القديمة للقراءة. بعد النشر واستقرار الكتالوج.
2. **فحص انحراف الخطة** (DB-08): استعلام للقراءة يقارن `UserAccounts.PlanExpiresAt` بالاشتراك أو الاستحقاق الفعال.
3. **الأعمدة الميتة** (DB-10): قرار منتج أولًا (أعمدة السوق السوري)، ثم Q17 يثبت أنها فارغة، ثم إزالتها من الكيان أولًا (الكود لا يقرؤها)، ثم DropColumn في نشر لاحق.
4. **`NormalizedPhoneNumber`**: يختفي محتواه بالـ backfill؛ حذف العمود نفسه خطوة Contract بعد أسابيع من استقرار الدخول بالـ hash.

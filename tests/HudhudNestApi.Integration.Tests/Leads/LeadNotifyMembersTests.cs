using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Notifications.Entities;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Notifications;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Leads;

/// <summary>
/// Work package 1 and 5 of the lead lifecycle: who in an office is told about a lead (owner only, or every member who can open the
/// inbox), that nobody is told twice, that one failing recipient never blocks the others, and what a private owner is told.
/// </summary>
public sealed class LeadNotifyMembersTests : LeadTestBase
{
    public LeadNotifyMembersTests() : base(new Dictionary<string, string?> { ["Leads:MaxNotifyRecipientsPerOffice"] = "3" }, Decorate) { }

    private static void Decorate(IServiceCollection services)
    {
        services.RemoveAll<INotificationService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<INotificationService>(sp => FailingNotifications.Wrap(sp.GetRequiredService<NotificationService>()));
    }

    /// <summary>Wraps the real service and fails the "lead received" call for chosen users, to prove the others are unaffected.</summary>
    public class FailingNotifications : DispatchProxy
    {
        public static readonly HashSet<Guid> FailFor = [];
        private INotificationService _inner = null!;

        public static INotificationService Wrap(INotificationService inner)
        {
            var proxy = Create<INotificationService, FailingNotifications>();
            ((FailingNotifications)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(INotificationService.NotifyLeadReceivedAsync) && args![0] is Guid id)
            {
                bool fail;
                lock (FailFor) fail = FailFor.Contains(id);
                if (fail) return Task.FromException(new InvalidOperationException("simulated push failure"));
            }
            try { return targetMethod.Invoke(_inner, args); }
            catch (TargetInvocationException ex) { throw ex.InnerException ?? ex; }
        }
    }

    private async Task<List<Notification>> NoticesAsync(Guid? assignment = null)
        => await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Notifications.AsNoTracking()
            .Where(n => n.Type == NotificationType.LeadReceived && (assignment == null || n.RelatedEntityId == assignment)).ToListAsync());

    private Task<Guid> AssignmentOfAsync(Guid agencyId)
        => Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking()
            .Where(x => x.AgencyId == agencyId).Select(x => x.Id).SingleAsync());

    [Fact]
    public async Task DefaultMode_NotifiesOwnerAndEveryUsableMember_ButNobodyElse()
    {
        var office = await MakeOfficeAsync("a", GovA, DistrictA1);
        var other = await MakeOfficeAsync("b", GovB);
        var staff1 = await AddMemberAsync(office, "s1");
        var staff2 = await AddMemberAsync(office, "s2");
        var banned = await AddMemberAsync(office, "banned", banned: true);
        var locked = await AddMemberAsync(office, "locked", lockedOut: true);
        var deleted = await AddMemberAsync(office, "deleted", deleted: true);
        var left = await AddMemberAsync(office, "left", left: true);
        var otherStaff = await AddMemberAsync(other, "otherstaff");

        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        Assert.Contains(office.AgencyId, await AssignedAgenciesAsync(reference));

        var notices = await NoticesAsync(await AssignmentOfAsync(office.AgencyId));
        Assert.Equal(new[] { office.Owner.Id, staff1.Id, staff2.Id }.Order(), notices.Select(n => n.RecipientId).Order());
        foreach (var id in new[] { banned.Id, locked.Id, deleted.Id, left.Id, otherStaff.Id, other.Owner.Id })
            Assert.DoesNotContain(notices, n => n.RecipientId == id);
        Assert.All(notices, n =>
        {
            Assert.DoesNotContain("Test Visitor", n.Message);
            Assert.Contains(reference, n.Message);
        });
    }

    [Fact]
    public async Task OwnerOnlyMode_NotifiesTheOwnerAlone()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var staff = await AddMemberAsync(office, "s1");
        var set = await As(office.Owner).PutAsJsonAsync("/api/office-leads/settings",
            new { acceptsBuy = true, acceptsRent = true, notifyMode = "OwnerOnly" });
        var json = await Json(set);
        Assert.Equal("OwnerOnly", json.GetProperty("notifyMode").GetString());

        await SubmitAsync(Lead(NewKey(), NewPhone(), "Rent", GovA));

        var notices = await NoticesAsync();
        Assert.Equal([office.Owner.Id], notices.Select(n => n.RecipientId).ToArray());
        Assert.DoesNotContain(notices, n => n.RecipientId == staff.Id);
    }

    [Fact]
    public async Task OnlyTheOwnerCanChangeTheMode_AndOldClientsKeepIt()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var staff = await AddMemberAsync(office, "s1");

        var byStaff = await As(staff).PutAsJsonAsync("/api/office-leads/settings",
            new { acceptsBuy = true, acceptsRent = true, notifyMode = "OwnerOnly" });
        Assert.Equal(HttpStatusCode.Forbidden, byStaff.StatusCode);

        var invalid = await As(office.Owner).PutAsJsonAsync("/api/office-leads/settings",
            new { acceptsBuy = true, acceptsRent = true, notifyMode = "Everybody" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        await Json(await As(office.Owner).PutAsJsonAsync("/api/office-leads/settings",
            new { acceptsBuy = true, acceptsRent = true, notifyMode = "OwnerOnly" }));
        // An older app sends no mode at all: the stored choice must survive.
        var legacy = await Json(await As(office.Owner).PutAsJsonAsync("/api/office-leads/settings", new { acceptsBuy = true, acceptsRent = false }));
        Assert.Equal("OwnerOnly", legacy.GetProperty("notifyMode").GetString());

        var read = await Json(await As(office.Owner).GetAsync("/api/office-leads/settings"));
        Assert.Equal(1, read.GetProperty("notifyRecipientCount").GetInt32());
    }

    [Fact]
    public async Task Retries_NeverSendASecondNotice_AndTheOwnerKeepsTheOriginalKey()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var staff = await AddMemberAsync(office, "s1");
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        var assignment = await AssignmentOfAsync(office.AgencyId);
        Assert.Equal(2, (await NoticesAsync()).Count);

        // Force the sweep to run again for the same assignment, twice.
        for (var i = 0; i < 2; i++)
        {
            await Factory.InScopeAsync(async s =>
            {
                var db = s.GetRequiredService<AppDbContext>();
                await db.LeadAssignments.ExecuteUpdateAsync(u => u.SetProperty(a => a.NotifiedAt, (DateTime?)null)
                    .SetProperty(a => a.CreatedAt, DateTime.UtcNow.AddMinutes(-10)));
                await s.GetRequiredService<LeadNotificationDispatcher>().SweepAsync(50, CancellationToken.None);
            });
        }

        var notices = await NoticesAsync();
        Assert.Equal(2, notices.Count);
        Assert.Equal($"lead:{assignment:N}", notices.Single(n => n.RecipientId == office.Owner.Id).DedupeKey);
        Assert.Equal($"lead:{assignment:N}:{staff.Id:N}", notices.Single(n => n.RecipientId == staff.Id).DedupeKey);
    }

    [Fact]
    public async Task OneFailingRecipient_DoesNotBlockTheOthers_AndIsRetriedAlone()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var staff1 = await AddMemberAsync(office, "s1");
        var staff2 = await AddMemberAsync(office, "s2");
        lock (FailingNotifications.FailFor) FailingNotifications.FailFor.Add(staff1.Id);
        try
        {
            await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));

            var first = await NoticesAsync();
            Assert.Equal(new[] { office.Owner.Id, staff2.Id }.Order(), first.Select(n => n.RecipientId).Order());
            var assignment = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking().SingleAsync());
            Assert.Null(assignment.NotifiedAt);
            Assert.True(assignment.NotifyAttempts >= 1);
        }
        finally
        {
            lock (FailingNotifications.FailFor) FailingNotifications.FailFor.Clear();
        }

        await Factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            await db.LeadAssignments.ExecuteUpdateAsync(u => u.SetProperty(a => a.CreatedAt, DateTime.UtcNow.AddMinutes(-10)));
            await s.GetRequiredService<LeadNotificationDispatcher>().SweepAsync(50, CancellationToken.None);
        });

        var after = await NoticesAsync();
        Assert.Equal(3, after.Count);
        Assert.Equal(1, after.Count(n => n.RecipientId == staff1.Id));
        Assert.Equal(1, after.Count(n => n.RecipientId == office.Owner.Id));
        Assert.NotNull((await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking().SingleAsync())).NotifiedAt);
    }

    [Fact]
    public async Task MembershipChanges_AreFollowed_AtTheNextSend()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var leaver = await AddMemberAsync(office, "leaver");
        await Factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var account = await db.UserAccounts.FirstAsync(u => u.Id == leaver.Id);
            account.LeaveAgency(DateTime.UtcNow);
            await db.SaveChangesAsync();
        });
        var joiner = await AddMemberAsync(office, "joiner");

        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));

        var notices = await NoticesAsync();
        Assert.Equal(new[] { office.Owner.Id, joiner.Id }.Order(), notices.Select(n => n.RecipientId).Order());
    }

    [Fact]
    public async Task MoreThanTheCap_ReachesTheOwnerAndTheLongestStandingMembers_AndAdminSeesTheWarning()
    {
        var office = await MakeOfficeAsync("a", GovA);          // cap is 3 in this class
        var m1 = await AddMemberAsync(office, "m1");
        var m2 = await AddMemberAsync(office, "m2");
        var m3 = await AddMemberAsync(office, "m3");
        var m4 = await AddMemberAsync(office, "m4");

        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));

        var notices = await NoticesAsync();
        Assert.Equal(new[] { office.Owner.Id, m1.Id, m2.Id }.Order(), notices.Select(n => n.RecipientId).Order());
        Assert.DoesNotContain(notices, n => n.RecipientId == m3.Id || n.RecipientId == m4.Id);

        var settings = await Json(await As(office.Owner).GetAsync("/api/office-leads/settings"));
        Assert.True(settings.GetProperty("notifyRecipientsCapped").GetBoolean());
        Assert.Equal(5, settings.GetProperty("notifyRecipientCount").GetInt32());

        var admin = await Json(await Admin.GetAsync("/api/admin/leads/offices?pageSize=50"));
        var row = admin.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("agencyId").GetGuid() == office.AgencyId);
        Assert.True(row.GetProperty("notifyRecipientsCapped").GetBoolean());
    }

    [Fact]
    public async Task OtherOfficesMember_CannotReadOrChangeThisOfficesSettings()
    {
        var a = await MakeOfficeAsync("a", GovA);
        var b = await MakeOfficeAsync("b", GovA);
        await Json(await As(b.Owner).PutAsJsonAsync("/api/office-leads/settings",
            new { acceptsBuy = true, acceptsRent = true, notifyMode = "OwnerOnly" }));

        var read = await Json(await As(a.Owner).GetAsync("/api/office-leads/settings"));
        Assert.Equal("AllAuthorizedMembers", read.GetProperty("notifyMode").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync("/api/office-leads/settings")).StatusCode);
    }

    [Fact]
    public async Task PrivateOwnerListing_OwnerGetsAGenericNoticeOncePerDay_WithoutAnyVisitorData()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var privateOwner = await Factory.SeedUserAsync("private-owner");
        var property = await MakePropertyAsync(privateOwner.Id, null, ListingType.ForSale, GovA);

        var phone = NewPhone();
        var reference = await SubmitAsync(Lead(NewKey(), phone, "Buy", GovA, propertyId: property));
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, propertyId: property));

        // The request itself goes to the office of the area; the owner of the private listing only hears of interest.
        Assert.Contains(office.AgencyId, await AssignedAgenciesAsync(reference));
        var ownerNotices = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Notifications.AsNoTracking()
            .Where(n => n.RecipientId == privateOwner.Id && n.Type == NotificationType.ListingInterest).ToListAsync());
        var notice = Assert.Single(ownerNotices);
        Assert.Equal(property, notice.PropertyId);
        Assert.DoesNotContain("Test Visitor", notice.Message);
        Assert.DoesNotContain(phone, notice.Message);
        Assert.DoesNotContain(reference, notice.Message);
        Assert.DoesNotContain(await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Notifications.AsNoTracking()
            .Where(n => n.RecipientId == privateOwner.Id).ToListAsync()), n => n.Type == NotificationType.LeadReceived);
    }

    [Fact]
    public async Task OfficeListing_DoesNotSendTheOwnerInterestNotice_ItGoesToTheListingOffice()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var property = await MakePropertyAsync(office.Owner.Id, office.AgencyId, ListingType.ForSale, GovA);

        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, propertyId: property));

        Assert.Empty(await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Notifications.AsNoTracking()
            .Where(n => n.Type == NotificationType.ListingInterest).ToListAsync()));
        Assert.Single(await NoticesAsync());
    }
}

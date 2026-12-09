using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Infrastructure.Persistence;


namespace HudhudNestApi.Integration.Tests.Leads
{
    /// <summary>
    /// The office inbox and the administrator pages: what an office sees, the counters, status and notes, isolation between
    /// offices, and administrator-only access.
    /// </summary>
    public sealed class OfficeAndAdminLeadTests : LeadTestBase
    {
        private Office _a = null!;
        private Office _b = null!;
        private string _ref = null!;
        private Guid _leadId;
        private string _phone = null!;

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            _a = await MakeOfficeAsync("a", GovA, DistrictA1);
            _b = await MakeOfficeAsync("b", GovA, DistrictA2);
            _phone = NewPhone();
            _ref = await SubmitAsync(Lead(NewKey(), _phone, "Buy", GovA, DistrictA1, extra: new
            {
                BudgetMin = 50000,
                BudgetMax = 90000,
                CurrencyCode = "USD",
                Email = "visitor@example.com",
                ContactTime = "Evening",
            }));
            _leadId = await LeadIdAsync(_ref);
        }

        private async Task<Guid> AssignmentOf(Office office)
            => await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking()
                .Where(a => a.AgencyId == office.AgencyId).Select(a => a.Id).SingleAsync());

        [Fact]
        public async Task Office_SeesItsLead_WithTheCustomersContactData()
        {
            var list = await Json(await As(_a.Owner).GetAsync("/api/office-leads"));
            Assert.Equal(1, list.GetProperty("totalCount").GetInt32());
            var item = list.GetProperty("items")[0];
            Assert.Equal(_ref, item.GetProperty("referenceCode").GetString());
            Assert.Equal("New", item.GetProperty("status").GetString());

            var id = await AssignmentOf(_a);
            var detail = await Json(await As(_a.Owner).GetAsync($"/api/office-leads/{id}"));
            Assert.Equal("Test Visitor", detail.GetProperty("customerName").GetString());
            Assert.StartsWith("+963", detail.GetProperty("phone").GetString());
            Assert.Equal("WhatsApp", detail.GetProperty("preferredContact").GetString());
            Assert.Equal("visitor@example.com", detail.GetProperty("email").GetString());
            Assert.Equal(50000m, detail.GetProperty("budgetMin").GetDecimal());
            Assert.Equal("USD", detail.GetProperty("currencyCode").GetString());
            Assert.Equal("Viewed", detail.GetProperty("status").GetString()); // opening marks it as viewed
            Assert.Equal(1, detail.GetProperty("otherOfficesCount").GetInt32());
            // Other offices appear as a count only: no name, no id.
            Assert.DoesNotContain("agencyId", detail.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task Office_SeesWhatTheCustomerIsLookingFor_InListAndDetail()
        {
            var typeId = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PropertyTypes.AsNoTracking()
                .OrderBy(t => t.Id).Select(t => t.Id).FirstAsync());
            var longDetails = "Looking for a quiet flat. " + new string('x', 400);
            var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Rent", GovA, DistrictA1, extra: new
            {
                PropertyTypeId = typeId,
                Details = longDetails,
                PersonsCount = 3,
                RentMonths = 6,
            }));

            var list = await Json(await As(_a.Owner).GetAsync("/api/office-leads"));
            var item = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("referenceCode").GetString() == reference);
            Assert.Equal(typeId, item.GetProperty("propertyTypeId").GetInt32());
            var preview = item.GetProperty("detailsPreview").GetString()!;
            Assert.StartsWith("Looking for a quiet flat.", preview);
            Assert.Equal(160, preview.Length);

            var assignment = await Factory.InScopeAsync(async s =>
            {
                var db = s.GetRequiredService<AppDbContext>();
                return await db.LeadAssignments.AsNoTracking()
                    .Where(a => a.AgencyId == _a.AgencyId && db.PublicLeads.Any(l => l.Id == a.LeadId && l.ReferenceCode == reference))
                    .Select(a => a.Id).SingleAsync();
            });
            var detail = await Json(await As(_a.Owner).GetAsync($"/api/office-leads/{assignment}"));
            Assert.Equal(typeId, detail.GetProperty("propertyTypeId").GetInt32());
            Assert.Equal(longDetails, detail.GetProperty("details").GetString());
            Assert.Equal(3, detail.GetProperty("personsCount").GetInt32());
            Assert.Equal(6, detail.GetProperty("rentMonths").GetInt32());
        }

        [Fact]
        public async Task Office_CannotReadOrChangeAnotherOfficesLead_NorSeeItInItsList()
        {
            var idOfA = await AssignmentOf(_a);

            Assert.Equal(HttpStatusCode.NotFound, (await As(_b.Owner).GetAsync($"/api/office-leads/{idOfA}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await As(_b.Owner).PostAsJsonAsync($"/api/office-leads/{idOfA}/status", new { status = "Contacted" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await As(_b.Owner).PostAsJsonAsync($"/api/office-leads/{idOfA}/notes", new { text = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await As(_b.Owner).GetAsync($"/api/office-leads/{Guid.NewGuid()}")).StatusCode);

            // A's lead was not touched by B's attempts.
            var row = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking().SingleAsync(a => a.Id == idOfA));
            Assert.Equal("New", row.Status.ToString());
            Assert.Null(row.ViewedAt);
        }

        [Fact]
        public async Task NonMember_AndAnonymous_CannotUseTheOfficeInbox()
        {
            var outsider = await Factory.SeedUserAsync("outsider");
            Assert.Equal(HttpStatusCode.Forbidden, (await As(outsider).GetAsync("/api/office-leads")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await As(outsider).GetAsync("/api/office-leads/stats")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync("/api/office-leads")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync($"/api/office-leads/{await AssignmentOf(_a)}")).StatusCode);
        }

        [Fact]
        public async Task Counters_FollowTheOfficesWork()
        {
            // Three more requests for office A.
            for (var i = 0; i < 3; i++) await SubmitAsync(Lead(NewKey(), NewPhone(), i == 0 ? "Rent" : "Buy", GovA, DistrictA1));

            var stats = await Json(await As(_a.Owner).GetAsync("/api/office-leads/stats"));
            Assert.Equal(4, stats.GetProperty("total").GetInt32());
            Assert.Equal(4, stats.GetProperty("new").GetInt32());
            Assert.Equal(0, stats.GetProperty("viewed").GetInt32());

            var rows = (await Json(await As(_a.Owner).GetAsync("/api/office-leads?pageSize=10"))).GetProperty("items").EnumerateArray()
                .Select(r => r.GetProperty("assignmentId").GetGuid()).ToList();

            await Json(await As(_a.Owner).GetAsync($"/api/office-leads/{rows[0]}"));                                                         // viewed
            await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{rows[1]}/status", new { status = "Contacted" }));            // contacted
            await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{rows[2]}/status", new { status = "InProgress" }));           // in progress
            await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{rows[3]}/status", new { status = "Completed" }));            // completed

            stats = await Json(await As(_a.Owner).GetAsync("/api/office-leads/stats"));
            Assert.Equal(4, stats.GetProperty("total").GetInt32());
            Assert.Equal(0, stats.GetProperty("new").GetInt32());
            Assert.Equal(4, stats.GetProperty("viewed").GetInt32());      // cumulative: acting on a lead implies opening it
            Assert.Equal(3, stats.GetProperty("contacted").GetInt32());   // contacted, in progress, completed
            Assert.Equal(1, stats.GetProperty("inProgress").GetInt32());
            Assert.Equal(1, stats.GetProperty("completed").GetInt32());
            Assert.Equal(0, stats.GetProperty("closedNoResult").GetInt32());

            // Office B received the same four requests (same governorate) and none of A's work shows in its counters.
            var other = await Json(await As(_b.Owner).GetAsync("/api/office-leads/stats"));
            Assert.Equal(4, other.GetProperty("total").GetInt32());
            Assert.Equal(4, other.GetProperty("new").GetInt32());
            Assert.Equal(0, other.GetProperty("viewed").GetInt32());
        }

        [Fact]
        public async Task Status_CannotGoBackToNew_AndANoteWithAnOutcomeMarksContact()
        {
            var id = await AssignmentOf(_a);
            var back = await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{id}/status", new { status = "New" });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, back.StatusCode);

            var detail = await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{id}/notes", new { text = "Called, will call back", outcome = "CallBackLater" }));
            Assert.Equal("Contacted", detail.GetProperty("status").GetString());
            Assert.Equal("CallBackLater", detail.GetProperty("lastOutcome").GetString());
            Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("firstContactedAt").ValueKind);
            Assert.Equal(1, detail.GetProperty("notes").GetArrayLength());
            Assert.Contains(detail.GetProperty("history").EnumerateArray(), h => h.GetProperty("to").GetString() == "Contacted");

            var empty = await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{id}/notes", new { text = "  " });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        }

        [Fact]
        public async Task InternalNotes_AreVisibleToTheirOfficeOnly_NotToOtherOfficesNorToTheAdminList()
        {
            var idA = await AssignmentOf(_a);
            var idB = await AssignmentOf(_b);
            await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{idA}/notes", new { text = "SECRET-NOTE-OF-A" }));

            var detailB = await Json(await As(_b.Owner).GetAsync($"/api/office-leads/{idB}"));
            Assert.Equal(0, detailB.GetProperty("notes").GetArrayLength());
            Assert.DoesNotContain("SECRET-NOTE-OF-A", detailB.GetRawText());

            var admin = await Admin.GetAsync($"/api/admin/leads/{_leadId}");
            Assert.DoesNotContain("SECRET-NOTE-OF-A", await admin.Content.ReadAsStringAsync());
            var adminList = await Admin.GetAsync("/api/admin/leads");
            Assert.DoesNotContain("SECRET-NOTE-OF-A", await adminList.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task OfficeFilters_NarrowByStatusKindPlaceDateAndSearch()
        {
            await SubmitAsync(Lead(NewKey(), NewPhone(), "Rent", GovA, DistrictA2));
            var id = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking()
                .Where(a => a.AgencyId == _a.AgencyId && a.LeadId == _leadId).Select(a => a.Id).SingleAsync());
            await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{id}/status", new { status = "Completed" }));

            async Task<int> Count(string query)
                => (await Json(await As(_a.Owner).GetAsync("/api/office-leads" + query))).GetProperty("totalCount").GetInt32();

            Assert.Equal(2, await Count(""));
            Assert.Equal(1, await Count("?status=Completed"));
            Assert.Equal(1, await Count("?kind=Rent"));
            Assert.Equal(1, await Count($"?districtId={DistrictA2}"));
            Assert.Equal(2, await Count($"?governorateId={GovA}"));
            Assert.Equal(0, await Count($"?governorateId={GovB}"));
            Assert.Equal(1, await Count($"?search={_ref}"));
            Assert.Equal(1, await Count($"?search={_phone[^6..]}"));
            Assert.Equal(2, await Count($"?from={Uri.EscapeDataString(DateTime.UtcNow.AddDays(-1).ToString("O"))}"));
            Assert.Equal(0, await Count($"?from={Uri.EscapeDataString(DateTime.UtcNow.AddDays(1).ToString("O"))}"));
        }

        [Fact]
        public async Task Admin_SeesEveryLead_WithOfficesViewsAndContacts()
        {
            var idA = await AssignmentOf(_a);
            await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{idA}/status", new { status = "Contacted" }));

            var list = await Json(await Admin.GetAsync("/api/admin/leads"));
            var row = list.GetProperty("items")[0];
            Assert.Equal(_ref, row.GetProperty("referenceCode").GetString());
            Assert.Equal(2, row.GetProperty("officesCount").GetInt32());
            Assert.Equal(1, row.GetProperty("viewedCount").GetInt32());
            Assert.Equal(1, row.GetProperty("contactedCount").GetInt32());

            var detail = await Json(await Admin.GetAsync($"/api/admin/leads/{_leadId}"));
            var offices = detail.GetProperty("offices").EnumerateArray().ToList();
            Assert.Equal(2, offices.Count);
            Assert.Equal("Contacted", offices.Single(o => o.GetProperty("agencyId").GetGuid() == _a.AgencyId).GetProperty("status").GetString());
            Assert.Equal("New", offices.Single(o => o.GetProperty("agencyId").GetGuid() == _b.AgencyId).GetProperty("status").GetString());
        }

        [Fact]
        public async Task Admin_SearchAndFilters_Work()
        {
            await SubmitAsync(Lead(NewKey(), NewPhone(), "Rent", GovB));
            async Task<int> Count(string query)
                => (await Json(await Admin.GetAsync("/api/admin/leads" + query))).GetProperty("totalCount").GetInt32();

            Assert.Equal(2, await Count(""));
            Assert.Equal(1, await Count($"?reference={_ref}"));
            Assert.Equal(1, await Count($"?reference={_ref.ToLowerInvariant()[3..8]}"));
            Assert.Equal(1, await Count($"?governorateId={GovA}"));
            Assert.Equal(1, await Count($"?governorateId={GovB}"));
            Assert.Equal(1, await Count($"?districtId={DistrictA1}"));
            Assert.Equal(1, await Count("?kind=Rent"));
            Assert.Equal(1, await Count("?status=NoEligibleOffice"));
            Assert.Equal(1, await Count("?status=Distributed"));
        }

        [Fact]
        public async Task Admin_Statistics_AreCorrect()
        {
            await SubmitAsync(Lead(NewKey(), NewPhone(), "Rent", GovB)); // nobody in GovB
            var idA = await AssignmentOf(_a);
            await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{idA}/status", new { status = "Completed" }));

            var stats = await Json(await Admin.GetAsync("/api/admin/leads/stats?days=30"));
            Assert.Equal(2, stats.GetProperty("totalLeads").GetInt32());
            Assert.Equal(1, stats.GetProperty("buyLeads").GetInt32());
            Assert.Equal(1, stats.GetProperty("rentLeads").GetInt32());
            Assert.Equal(2, stats.GetProperty("anonymousLeads").GetInt32());
            Assert.Equal(1, stats.GetProperty("noEligibleOffice").GetInt32());
            Assert.Equal(2, stats.GetProperty("assignments").GetInt32());
            Assert.Equal(1, stats.GetProperty("viewed").GetInt32());
            Assert.Equal(1, stats.GetProperty("contacted").GetInt32());
            Assert.Equal(1, stats.GetProperty("completed").GetInt32());
            Assert.Equal(0.5, stats.GetProperty("contactRate").GetDouble());

            var offices = await Json(await Admin.GetAsync("/api/admin/leads/offices"));
            var rowA = offices.GetProperty("items").EnumerateArray().Single(o => o.GetProperty("agencyId").GetGuid() == _a.AgencyId);
            Assert.Equal(1, rowA.GetProperty("assigned").GetInt32());
            Assert.Equal(1.0, rowA.GetProperty("contactRate").GetDouble());
        }

        [Fact]
        public async Task Unhandled_FlagsLeadsNobodyContactedAfterTheWindow()
        {
            // Unhandled now means "flagged by the escalation job after the working-day threshold" (it was 24 hours before
            // 2026-12-09): move the request back ten days and let the real job logic run.
            await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.CreatedAt, DateTime.UtcNow.AddDays(-10))));
            await Factory.InScopeAsync(s => s.GetRequiredService<HudhudNestApi.Application.Leads.LeadEscalationService>().RunBatchAsync(CancellationToken.None));

            var unhandled = await Json(await Admin.GetAsync("/api/admin/leads?unhandled=true"));
            Assert.Equal(1, unhandled.GetProperty("totalCount").GetInt32());
            Assert.True(unhandled.GetProperty("items")[0].GetProperty("isUnhandled").GetBoolean());

            await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{await AssignmentOf(_a)}/status", new { status = "Contacted" }));
            var after = await Json(await Admin.GetAsync("/api/admin/leads?unhandled=true"));
            Assert.Equal(0, after.GetProperty("totalCount").GetInt32());
        }

        [Fact]
        public async Task AdminEndpoints_RefuseEveryoneButAdmins()
        {
            var paths = new[] { "/api/admin/leads", "/api/admin/leads/stats", "/api/admin/leads/offices", $"/api/admin/leads/{_leadId}" };
            foreach (var path in paths)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync(path)).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await As(_a.Owner).GetAsync(path)).StatusCode);
            }
            Assert.Equal(HttpStatusCode.Forbidden, (await As(_a.Owner).PostAsJsonAsync($"/api/admin/leads/{_leadId}/redistribute", new { })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await As(_a.Owner).PostAsJsonAsync($"/api/admin/leads/offices/{_b.AgencyId}/block", new { reason = "x" })).StatusCode);
        }

        [Fact]
        public async Task BlockingAnOffice_StopsNewLeads_KeepsOldOnes_AndRequiresAReason()
        {
            var noReason = await Admin.PostAsJsonAsync($"/api/admin/leads/offices/{_a.AgencyId}/block", new { reason = " " });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, noReason.StatusCode);

            (await Admin.PostAsJsonAsync($"/api/admin/leads/offices/{_a.AgencyId}/block", new { reason = "unanswered requests" })).EnsureSuccessStatusCode();
            var fresh = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
            Assert.DoesNotContain(_a.AgencyId, await AssignedAgenciesAsync(fresh));

            // The lead it already had stays visible to it.
            Assert.Equal(1, (await Json(await As(_a.Owner).GetAsync("/api/office-leads"))).GetProperty("totalCount").GetInt32());
            var blocked = await Json(await Admin.GetAsync("/api/admin/leads/offices?blockedOnly=true"));
            Assert.Equal(1, blocked.GetProperty("totalCount").GetInt32());

            (await Admin.PostAsync($"/api/admin/leads/offices/{_a.AgencyId}/unblock", null)).EnsureSuccessStatusCode();
            var after = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
            Assert.Contains(_a.AgencyId, await AssignedAgenciesAsync(after));
        }

        [Fact]
        public async Task OnlyTheOwner_ChangesTheOfficesLeadPreferences()
        {
            var agent = await Factory.SeedUserAsync("agent");
            await Factory.JoinAgencyAsync(agent.Id, _a.AgencyId);

            Assert.Equal(HttpStatusCode.Forbidden, (await As(agent).PutAsJsonAsync("/api/office-leads/settings", new { acceptsBuy = false, acceptsRent = true })).StatusCode);
            // A member can still work the inbox.
            Assert.Equal(1, (await Json(await As(agent).GetAsync("/api/office-leads"))).GetProperty("totalCount").GetInt32());

            var saved = await Json(await As(_a.Owner).PutAsJsonAsync("/api/office-leads/settings", new { acceptsBuy = false, acceptsRent = true }));
            Assert.False(saved.GetProperty("acceptsBuy").GetBoolean());
            var fresh = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
            Assert.DoesNotContain(_a.AgencyId, await AssignedAgenciesAsync(fresh));
        }
    }
}

using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Notifications.Entities;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Architecture.Tests.Persistence;

/// <summary>
/// EF warned at model build (20601) that Notification.Priority has a database default but no sentinel, so a
/// notification created as Low (the enum's 0) was stored as Normal. The catalog marks several kinds as Low
/// (price change, review added, demand match), so the stored priority differed from the intended one.
/// </summary>
[Trait("Category", "Persistence")]
public sealed class NotificationPriorityMappingTests
{
    [Fact(DisplayName = "Notification priority Low is written explicitly instead of being replaced by the database default")]
    public void Priority_sentinel_is_the_database_default_so_low_is_not_swallowed()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=model_diff_only;Username=none;Password=none")
            .Options;
        using var context = new AppDbContext(options);

        var property = context.Model.FindEntityType(typeof(Notification))!.FindProperty(nameof(Notification.Priority))!;

        Assert.Equal(NotificationPriority.Normal, property.Sentinel);
        Assert.Equal(NotificationPriority.Normal, property.GetDefaultValue());
    }
}

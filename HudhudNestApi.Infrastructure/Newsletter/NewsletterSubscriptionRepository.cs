using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Newsletter;
using HudhudNestApi.Domain.Newsletter.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Newsletter;

public sealed class NewsletterSubscriptionRepository : INewsletterSubscriptionRepository
{
    private readonly AppDbContext _db;

    public NewsletterSubscriptionRepository(AppDbContext db) => _db = db;

    public void Add(NewsletterSubscription subscription) => _db.NewsletterSubscriptions.Add(subscription);

    public Task<NewsletterSubscription?> GetByEmailHashAsync(string emailHash, CancellationToken ct = default)
        => _db.NewsletterSubscriptions.Include(s => s.Events).FirstOrDefaultAsync(s => s.EmailHash == emailHash, ct);

    public Task<NewsletterSubscription?> GetByConfirmationTokenHashAsync(string tokenHash, CancellationToken ct = default)
        => _db.NewsletterSubscriptions.Include(s => s.Events).FirstOrDefaultAsync(s => s.ConfirmationTokenHash == tokenHash, ct);

    public Task<NewsletterSubscription?> GetByUnsubscribeTokenAsync(string token, CancellationToken ct = default)
        => _db.NewsletterSubscriptions.Include(s => s.Events).FirstOrDefaultAsync(s => s.UnsubscribeToken == token, ct);

    public async Task<IReadOnlyList<NewsletterSubscription>> GetByUserIdAsync(Guid userId, CancellationToken ct = default)
        => await _db.NewsletterSubscriptions.Include(s => s.Events).Where(s => s.UserId == userId).ToListAsync(ct);
}

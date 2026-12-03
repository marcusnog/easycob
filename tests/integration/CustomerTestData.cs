using EasyCob.Core.Data;
using EasyCob.Core.Modules.Customers;
using EasyCob.Core.Modules.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.IntegrationTests;

internal static class CustomerTestData
{
    public static string Document()
    {
        var digits = Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10)).ToList();
        if (digits.Distinct().Count() == 1) digits[0] = (digits[0] + 1) % 10;
        for (var length = 9; length <= 10; length++)
        {
            var sum = 0;
            for (var i = 0; i < length; i++) sum += digits[i] * (length + 1 - i);
            var remainder = sum % 11;
            digits.Add(remainder < 2 ? 0 : 11 - remainder);
        }
        return string.Concat(digits);
    }

    public static async Task<Guid> PortfolioAsync(EasyCobDbContext db, Guid tenantId)
    {
        var subject = $"test-{tenantId}-Finance";
        var user = await db.Users.SingleOrDefaultAsync(x => x.ExternalId == subject);
        if (user is null)
        {
            user = new User { ExternalId = subject, Email = "test@example.com", Role = UserRole.Finance };
            db.Users.Add(user);
        }
        var name = Guid.NewGuid().ToString("N");
        var portfolio = new Portfolio { Name = name, NormalizedName = name.ToUpperInvariant(), ResponsibleUserId = user.Id };
        db.Portfolios.Add(portfolio);
        await db.SaveChangesAsync();
        return portfolio.Id;
    }
}

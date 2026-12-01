using EasyCob.Core.Data;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.IntegrationTests;

public sealed class SubscriptionMappingTests
{
    private static EasyCobDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<EasyCobDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new EasyCobDbContext(options, new TenantContext { TenantId = Guid.NewGuid() });
    }

    [Fact]
    public void Model_ProductsAndSubscriptions_HaveTenantQueryFiltersAndAlternateKeys()
    {
        using var db = CreateContext();

        foreach (var type in new[] { typeof(Product), typeof(Subscription) })
        {
            var entity = db.Model.FindEntityType(type);
            Assert.NotNull(entity);
            Assert.NotEmpty(entity.GetDeclaredQueryFilters());
            Assert.Contains(entity.GetKeys(), key =>
                !key.IsPrimaryKey()
                && key.Properties.Select(p => p.Name).SequenceEqual(new[] { "TenantId", "Id" }));
        }
    }

    [Fact]
    public void Model_Charge_HasCompositeRestrictForeignKeyToSubscription()
    {
        using var db = CreateContext();
        var charge = db.Model.FindEntityType(typeof(Charge))!;

        var fk = Assert.Single(charge.GetForeignKeys(), x => x.PrincipalEntityType.ClrType == typeof(Subscription));
        Assert.Equal(new[] { "TenantId", "SubscriptionId" }, fk.Properties.Select(p => p.Name));
        Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
    }

    [Fact]
    public void Model_Charge_HasUniqueSubscriptionPeriodIndexFilteredByNullSubscription()
    {
        using var db = CreateContext();
        var charge = db.Model.FindEntityType(typeof(Charge))!;

        var index = Assert.Single(charge.GetIndexes(), x =>
            x.Properties.Select(p => p.Name).SequenceEqual(new[] { "TenantId", "SubscriptionId", "PeriodDate" }));
        Assert.True(index.IsUnique);
        Assert.Equal("subscription_id IS NOT NULL", index.GetFilter());
    }
}

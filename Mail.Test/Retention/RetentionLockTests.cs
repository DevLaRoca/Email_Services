using Mail.Api.Data;
using Mail.Api.Retention;
using Mail.Test.Db;
using Microsoft.EntityFrameworkCore;

namespace Mail.Test.Retention;

[Collection("db")]
public sealed class RetentionLockTests(LocalDbFixture db)
{
    private const string Skip = "LocalDB no disponible";

    [Fact]
    public async Task SegundoContexto_NoObtieneElCandadoHastaQueSeLibera()
    {
        Assert.SkipUnless(db.Available, Skip);
        await using var first = NewContext();
        await using var second = NewContext();
        await first.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await second.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);

        Assert.True(await RetentionLock.TryAcquireAsync(first, TestContext.Current.CancellationToken));
        Assert.False(await RetentionLock.TryAcquireAsync(second, TestContext.Current.CancellationToken));

        await RetentionLock.ReleaseAsync(first, TestContext.Current.CancellationToken);

        Assert.True(await RetentionLock.TryAcquireAsync(second, TestContext.Current.CancellationToken));
        await RetentionLock.ReleaseAsync(second, TestContext.Current.CancellationToken);
    }

    private MailDbContext NewContext() => new(
        new DbContextOptionsBuilder<MailDbContext>()
            .UseSqlServer(db.ConnectionString, sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail"))
            .Options);
}

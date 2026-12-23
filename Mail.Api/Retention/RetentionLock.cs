using Mail.Api.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Mail.Api.Retention;

internal static class RetentionLock
{
    private const string AcquireSql = """
        DECLARE @r int;
        EXEC @r = sp_getapplock @Resource = N'mail-services:retention', @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = 0;
        SELECT @r AS [Value];
        """;

    private const string ReleaseSql = """
        EXEC sp_releaseapplock @Resource = N'mail-services:retention', @LockOwner = N'Session';
        """;

    // Requiere la conexión del contexto ya abierta (OpenConnectionAsync); el candado es de sesión.
    public static async Task<bool> TryAcquireAsync(MailDbContext db, CancellationToken ct)
    {
        var result = await db.Database.SqlQueryRaw<int>(AcquireSql).ToListAsync(ct).ConfigureAwait(false);
        return result.Count == 1 && result[0] >= 0;
    }

    public static async Task ReleaseAsync(MailDbContext db, CancellationToken ct) =>
        await db.Database.ExecuteSqlRawAsync(ReleaseSql, ct).ConfigureAwait(false);
}

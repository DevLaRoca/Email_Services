namespace Mail.Api.Sending;

public static class RetryPolicy
{
    public static readonly TimeSpan[] Delays = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(6)];

    /// attempts = intentos ya hechos (incluido el que acaba de fallar), 1-based. Devuelve null si se agotaron.
    public static TimeSpan? NextDelay(int attempts) => attempts >= 1 && attempts <= Delays.Length ? Delays[attempts - 1] : null;
}

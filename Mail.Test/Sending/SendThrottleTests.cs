using Mail.Api.Sending;
using Microsoft.Extensions.Options;

namespace Mail.Test.Sending;

public class SendThrottleTests
{
    [Fact]
    public void TryAcquire_ConDosPorMinuto_DaTrueTrueFalse()
    {
        using var throttle = new SendThrottle(Options.Create(new SendingOptions { MaxPerMinute = 2 }));

        Assert.True(throttle.TryAcquire());
        Assert.True(throttle.TryAcquire());
        Assert.False(throttle.TryAcquire());
    }

    [Fact]
    public async Task WaitAsync_SinLimite_NoEspera()
    {
        using var throttle = new SendThrottle(Options.Create(new SendingOptions { MaxPerMinute = 0 }));

        await throttle.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(throttle.TryAcquire());
    }
}

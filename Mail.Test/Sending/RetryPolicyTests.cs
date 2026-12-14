using Mail.Api.Sending;

namespace Mail.Test.Sending;

public class RetryPolicyTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 5)]
    [InlineData(3, 30)]
    [InlineData(4, 120)]
    [InlineData(5, 360)]
    public void NextDelay_DentroDelRango_DevuelveLaDemora(int attempts, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), RetryPolicy.NextDelay(attempts));

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    public void NextDelay_FueraDelRango_EsNull(int attempts) =>
        Assert.Null(RetryPolicy.NextDelay(attempts));
}

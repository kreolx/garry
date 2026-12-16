namespace Hogsmeade.Server.Modules.Auth;

public sealed class PhoneAuthOptions
{
    public bool Enabled { get; set; }
    public int CodeLength { get; set; } = 6;
    public int CodeTtlSeconds { get; set; } = 300;
    public int ResendCooldownSeconds { get; set; } = 60;
    public int MaxVerifyAttempts { get; set; } = 5;
    public int MaxCodesPerPhone { get; set; } = 5;
    public int MaxCodesPerIp { get; set; } = 10;
    public int RateWindowMinutes { get; set; } = 60;

    public bool IsConfigured(P1SmsOptions p1sms) => Enabled && p1sms.IsConfigured;
}

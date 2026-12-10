namespace CineFind.Api;

public class RateLimitSettings
{
    public int PermitLimit { get; set; } = 30;
    public int WindowSeconds { get; set; } = 60;
}
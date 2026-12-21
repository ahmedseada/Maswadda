using Maswadda.Application.Ports;

namespace Maswadda.Infrastructure.SystemServices;

/// <summary>Production system clock backed by <see cref="DateTimeOffset.UtcNow"/>.</summary>
public sealed class SystemDateTimeProvider : IDateTimeProvider
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

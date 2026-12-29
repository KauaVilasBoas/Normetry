using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace Normetry.Application.Auditing;

/// <summary>
/// Where a page of the audit trail ended: the time and id of its last event. Clients get it as
/// opaque text and send it back unchanged.
/// </summary>
public sealed record AuditCursor(DateTimeOffset OccurredAt, Guid Id)
{
    private const char Separator = '_';

    public string Encode() =>
        Base64Url.EncodeToString(
            Encoding.UTF8.GetBytes(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{OccurredAt.UtcTicks}{Separator}{Id:N}"
                )
            )
        );

    public static AuditCursor? TryParse(string? text)
    {
        if (string.IsNullOrEmpty(text) || !Base64Url.IsValid(text))
        {
            return null;
        }
        var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(text)).Split(Separator);
        return
            parts.Length == 2
            && long.TryParse(
                parts[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var ticks
            )
            && ticks <= DateTimeOffset.MaxValue.UtcTicks
            && Guid.TryParseExact(parts[1], "N", out var id)
            ? new(new DateTimeOffset(ticks, TimeSpan.Zero), id)
            : null;
    }
}

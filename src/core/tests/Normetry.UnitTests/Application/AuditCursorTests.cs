using Normetry.Application.Auditing;
using Xunit;

namespace Normetry.UnitTests.Application;

public sealed class AuditCursorTests
{
    [Fact]
    public void A_cursor_survives_the_round_trip_as_opaque_text()
    {
        var cursor = new AuditCursor(
            new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero).AddTicks(1234567),
            Guid.CreateVersion7()
        );

        var text = cursor.Encode();

        Assert.Equal(cursor, AuditCursor.TryParse(text));
        Assert.Matches("^[A-Za-z0-9_-]+$", text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a cursor")]
    [InlineData("AAAA")]
    [InlineData("MTIz")] // "123": no id
    [InlineData("OTk5OTk5OTk5OTk5OTk5OTk5OV8wMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMA")] // ticks past the last date
    public void Anything_else_is_not_a_cursor(string? text) =>
        Assert.Null(AuditCursor.TryParse(text));
}

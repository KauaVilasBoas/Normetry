using System.Diagnostics.CodeAnalysis;

namespace Normetry.Application.Identity;

/// <summary>
/// A user's <c>sub</c> as the id Lumen.Authorization knows them by (ADR 016). Only the canonical
/// form counts, lower-case 8-4-4-4-12, exactly as the identity provider issues it: two spellings
/// of one UUID are two users in <c>core.users</c>, and must never be one user to Lumen. Any other
/// <c>sub</c> holds no profile and cannot be assigned one. The one place a <c>sub</c> becomes a
/// <see cref="Guid"/>.
/// </summary>
public static class SubjectId
{
    public static bool TryParse([NotNullWhen(true)] string? sub, out Guid subject) =>
        Guid.TryParseExact(sub, "D", out subject) && subject.ToString() == sub;
}

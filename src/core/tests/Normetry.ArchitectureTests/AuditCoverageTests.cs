using System.Reflection;
using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Auditing;
using Xunit;

namespace Normetry.ArchitectureTests;

/// <summary>
/// ADR 017: every command either leaves a row in the audit trail (<see cref="IAuditedCommand"/>)
/// or says why it does not (<see cref="NotAuditedAttribute"/>). A new command with neither, or
/// with both, fails here.
/// </summary>
public class AuditCoverageTests
{
    private static readonly Type[] ApplicationTypes = typeof(Application.AssemblyMarker)
        .Assembly.GetTypes()
        .Where(type => type is { IsClass: true, IsAbstract: false })
        .ToArray();

    [Fact]
    public void Every_command_is_audited_or_says_why_it_is_not()
    {
        var commands = ApplicationTypes.Where(IsCommand).ToArray();

        Assert.NotEmpty(commands);
        Assert.Empty(Problems(commands));
    }

    [Fact]
    public void Only_commands_are_audited()
    {
        Assert.DoesNotContain(ApplicationTypes, type =>
            !IsCommand(type)
            && (
                typeof(IAuditedCommand).IsAssignableFrom(type)
                || type.GetCustomAttribute<NotAuditedAttribute>() is not null
            )
        );
    }

    [Fact]
    public void An_audited_command_names_a_fixed_target_kind()
    {
        var audited = ApplicationTypes
            .Where(type => typeof(IAuditedCommand).IsAssignableFrom(type))
            .ToArray();

        Assert.NotEmpty(audited);
        foreach (var type in audited)
        {
            // Built without its constructor: only the kind is read, and no command computes it.
            var command = (IAuditedCommand)
                System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            if (command.Target is { } target)
            {
                Assert.Contains(target.Kind, AuditTargetKinds.All);
            }
        }
    }

    [Fact]
    public void The_check_fails_on_a_command_with_neither_or_both()
    {
        Assert.Equal(
            [
                $"{nameof(Unmarked)}: implement IAuditedCommand or add [NotAudited(reason)]",
                $"{nameof(MarkedTwice)}: IAuditedCommand and [NotAudited] together",
                $"{nameof(NoReason)}: [NotAudited] needs its reason",
            ],
            Problems([
                typeof(Unmarked),
                typeof(MarkedTwice),
                typeof(NoReason),
                typeof(Audited),
                typeof(LeftOut),
            ])
        );
    }

    private static bool IsCommand(Type type) =>
        type.GetInterfaces()
            .Any(contract =>
                contract == typeof(ICommand)
                || contract.IsGenericType
                    && contract.GetGenericTypeDefinition() == typeof(ICommand<>)
            );

    private static string[] Problems(IEnumerable<Type> commands) =>
        [
            .. commands.SelectMany<Type, string>(type =>
                (
                    typeof(IAuditedCommand).IsAssignableFrom(type),
                    type.GetCustomAttribute<NotAuditedAttribute>()
                ) switch
                {
                    (false, null) =>
                    [
                        $"{type.Name}: implement IAuditedCommand or add [NotAudited(reason)]",
                    ],
                    (true, not null) => [$"{type.Name}: IAuditedCommand and [NotAudited] together"],
                    (false, { Reason: var reason }) when string.IsNullOrWhiteSpace(reason) =>
                    [
                        $"{type.Name}: [NotAudited] needs its reason",
                    ],
                    _ => [],
                }
            ),
        ];

    private sealed record Unmarked : ICommand;

    [NotAudited("Both at once.")]
    private sealed record MarkedTwice : ICommand<Guid>, IAuditedCommand
    {
        public AuditTarget? Target => null;
    }

    [NotAudited(" ")]
    private sealed record NoReason : ICommand;

    private sealed record Audited : ICommand, IAuditedCommand
    {
        public AuditTarget? Target => null;

        public Guid? CreatedId(Result result) => null;
    }

    [NotAudited("A reason.")]
    private sealed record LeftOut : ICommand;
}

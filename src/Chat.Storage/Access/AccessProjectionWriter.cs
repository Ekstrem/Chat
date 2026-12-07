using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using Chat.InternalContracts;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.EntityFrameworkCore;

namespace Chat.Storage.Access;

/// <summary>Атомарная запись agent_access и delegation_audit для incremental и Rebuild.</summary>
public sealed class AccessProjectionWriter
{
    private readonly ReadDbContext _db;
    private readonly IReadModelStore<IAccessControl, AgentAccessReadModel> _access;
    private readonly IReadModelStore<IAccessControl, DelegationAuditReadModel> _audit;

    public AccessProjectionWriter(
        ReadDbContext db,
        IReadModelStore<IAccessControl, AgentAccessReadModel> access,
        IReadModelStore<IAccessControl, DelegationAuditReadModel> audit)
    {
        _db = db;
        _access = access;
        _audit = audit;
    }

    public async Task UpsertAsync(
        AgentAccessReadModel row,
        IReadOnlyList<DelegationAuditReadModel> auditRows,
        CancellationToken cancellationToken)
    {
        if (!_db.Database.IsRelational())
        {
            await WriteAllAsync(row, auditRows, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await WriteAllAsync(row, auditRows, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    internal static AgentAccessReadModel Build(
        Guid id,
        long version,
        IEnumerable<KeyValuePair<string, IValueObject>> values,
        AgentAccessReadModel? existing)
    {
        var root = values.FirstOrDefault(item => item.Key == "Root").Value as IAgentAccessRoot;
        var write = values.FirstOrDefault(item => item.Key == "WriteAccess").Value as IWriteAccess;
        var read = values.FirstOrDefault(item => item.Key == "ReadAccess").Value as IReadAccess;
        var delegations = values.FirstOrDefault(item => item.Key == "Delegations").Value as TopicDelegationList;
        var managers = values.FirstOrDefault(item => item.Key == "Managers").Value as AccessManagerList;

        return new AgentAccessReadModel
        {
            Id = id,
            Product = root?.Product ?? existing?.Product ?? string.Empty,
            Role = root?.Role ?? existing?.Role ?? string.Empty,
            WriteTargets = write is null
                ? existing?.WriteTargets ?? new List<AccessTargetReadModel>()
                : write.Targets.Select(MapTarget).ToList(),
            ReadTargets = read is null
                ? existing?.ReadTargets ?? new List<AccessTargetReadModel>()
                : read.Targets.Select(MapTarget).ToList(),
            Delegations = delegations is null
                ? existing?.Delegations ?? new List<DelegationReadModel>()
                : delegations.Items.Select(MapDelegation).ToList(),
            Managers = managers is null
                ? existing?.Managers ?? new List<string>()
                : managers.Items.Select(manager => manager.ManagerRole).ToList(),
            Version = version
        };
    }

    internal static IReadOnlyList<DelegationAuditReadModel> BuildAudit(
        string commandName,
        string actor,
        long at,
        AgentAccessReadModel row,
        AgentAccessReadModel? existing)
    {
        if (commandName != "DelegateTopic" && commandName != "RevokeDelegation")
        {
            return Array.Empty<DelegationAuditReadModel>();
        }

        var previous = existing?.Delegations ?? new List<DelegationReadModel>();
        var revoked = commandName == "RevokeDelegation";
        var changed = row.Delegations.Where(current =>
        {
            var old = previous.FirstOrDefault(candidate => SameKey(candidate, current));
            return revoked
                ? old is not null && old.RevokedAt is null && current.RevokedAt is not null
                : old is null
                  || old.ExpiresAt != current.ExpiresAt
                  || old.RevokedAt != current.RevokedAt
                  || old.RevokedBy != current.RevokedBy;
        }).ToList();
        var action = revoked ? "revoked" : "delegated";

        return changed.Select(delegation => new DelegationAuditReadModel
        {
            Id = DeterministicId.For(
                "delegation_audit",
                row.Id.ToString("N"),
                at.ToString(),
                action,
                delegation.Delegator,
                ((int)delegation.TopicKind).ToString(),
                delegation.TopicId,
                delegation.TopicProduct),
            At = at,
            Actor = actor,
            Action = action,
            Delegation = new DelegationAuditEntry
            {
                Delegator = delegation.Delegator,
                Delegate = $"{row.Role}@{row.Product}",
                TopicKind = delegation.TopicKind,
                TopicId = delegation.TopicId,
                TopicProduct = delegation.TopicProduct,
                ExpiresAt = delegation.ExpiresAt,
                RevokedAt = delegation.RevokedAt,
                RevokedBy = delegation.RevokedBy
            }
        }).ToList();
    }

    private async Task WriteAllAsync(
        AgentAccessReadModel row,
        IReadOnlyList<DelegationAuditReadModel> auditRows,
        CancellationToken cancellationToken)
    {
        await _access.UpsertAsync(row, cancellationToken).ConfigureAwait(false);
        foreach (var auditRow in auditRows)
        {
            await _audit.UpsertAsync(auditRow, cancellationToken).ConfigureAwait(false);
        }
    }

    private static AccessTargetReadModel MapTarget(IAccessTarget target)
        => new()
        {
            Target = target.Target,
            GrantedAt = target.GrantedAt,
            ExpiresAt = target.ExpiresAt,
            RevokedAt = target.RevokedAt,
            Throttle = target.Throttle is null
                ? null
                : new ThrottleReadModel
                {
                    MaxPerHour = target.Throttle.MaxPerHour,
                    MaxPerWindow = target.Throttle.MaxPerWindow,
                    WindowMs = target.Throttle.WindowMs,
                    EscalationRole = target.Throttle.EscalationRole
                }
        };

    private static DelegationReadModel MapDelegation(ITopicDelegation delegation)
        => new()
        {
            Delegator = delegation.Delegator,
            TopicKind = delegation.TopicKind,
            TopicId = delegation.TopicId,
            TopicProduct = delegation.TopicProduct,
            ExpiresAt = delegation.ExpiresAt,
            RevokedAt = delegation.RevokedAt,
            RevokedBy = delegation.RevokedBy
        };

    private static bool SameKey(DelegationReadModel left, DelegationReadModel right)
        => AgentAccessIdentity.SameAgent(left.Delegator, right.Delegator)
           && left.TopicKind == right.TopicKind
           && string.Equals(left.TopicId, right.TopicId, StringComparison.Ordinal)
           && string.Equals(left.TopicProduct, right.TopicProduct, StringComparison.OrdinalIgnoreCase);
}

using Agents.Domain.Abstraction;
using Agents.Domain.Specifications;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Agents.Domain.Implementation;

/// <summary>Агрегат Agent: RegisterSession / DeregisterSession / RemoveAgent.</summary>
internal sealed class Aggregate : IAgentsAggregate
{
    private readonly IAgentAnemicModel _model;

    private Aggregate(IAgentAnemicModel model) => _model = model;

    public static Aggregate CreateInstance(IAgentAnemicModel model) => new(model);

    public Guid Id => _model.Id;
    public long Version => _model.Version;
    public string CommandName => _model.CommandName;
    public string SubjectName => _model.SubjectName;
    public Guid CorrelationToken => _model.CorrelationToken;
    public IDictionary<string, IValueObject> Invariants => _model.Invariants;
    public IDictionary<string, IValueObject> GetValueObjects() => _model.GetValueObjects();

    public AggregateResult<IAgents, IAgentAnemicModel> RegisterSession(
        ICommandToAggregate command,
        string product,
        string role,
        string sessionId)
    {
        var sameBinding = _model.State == AgentState.Bound
                          && _model.SessionBinding is not null
                          && string.Equals(_model.SessionBinding.SessionId, sessionId, StringComparison.Ordinal);
        var version = ResolveVersion(command);
        IAgentAnemicModel candidate = sameBinding
            ? _model
            : new AnemicModel
            {
                Id = _model.Id == Guid.Empty ? Guid.NewGuid() : _model.Id,
                Version = version,
                CommandName = command.CommandName,
                SubjectName = command.SubjectName,
                CorrelationToken = command.CorrelationToken,
                Root = AgentRoot.CreateInstance(product, role),
                SessionBinding = SessionBinding.CreateInstance(sessionId, version),
                State = AgentState.Bound
            };

        return AggregateOperation<IAgents>.Commit(_model, candidate)
            .ValidateCommand<NotRemovedValidator>()
            .ValidateCommand<AgentRootValidator>()
            .ValidateCommand<AgentIdentityValidator>()
            .ValidateCommand<SessionBindingValidator>()
            .WithoutStateAssertions();
    }

    public AggregateResult<IAgents, IAgentAnemicModel> DeregisterSession(ICommandToAggregate command)
    {
        var alreadyUnbound = _model.State == AgentState.Unbound && _model.SessionBinding is null;
        var candidate = !HasIdentity(_model) || alreadyUnbound
            ? _model
            : new AnemicModel
            {
                Id = _model.Id,
                Version = ResolveVersion(command),
                CommandName = command.CommandName,
                SubjectName = command.SubjectName,
                CorrelationToken = command.CorrelationToken,
                Root = _model.Root,
                SessionBinding = null,
                State = AgentState.Unbound
            };

        return AggregateOperation<IAgents>.Commit(_model, candidate)
            .ValidateCommand<NotRemovedValidator>()
            .ValidateCommand<AgentRootValidator>()
            .ValidateCommand<SessionBindingValidator>()
            .WithoutStateAssertions();
    }

    public AggregateResult<IAgents, IAgentAnemicModel> RemoveAgent(ICommandToAggregate command)
    {
        var candidate = new AnemicModel
        {
            Id = _model.Id,
            Version = ResolveVersion(command),
            CommandName = command.CommandName,
            SubjectName = command.SubjectName,
            CorrelationToken = command.CorrelationToken,
            Root = _model.Root,
            SessionBinding = null,
            State = AgentState.Removed
        };

        return AggregateOperation<IAgents>.Commit(_model, candidate)
            .ValidateCommand<NotRemovedValidator>()
            .ValidateCommand<AgentRootValidator>()
            .ValidateCommand<SessionBindingValidator>()
            .WithoutStateAssertions();
    }

    private static bool HasIdentity(IAgentAnemicModel model)
        => !string.IsNullOrWhiteSpace(model.Root.Product) || !string.IsNullOrWhiteSpace(model.Root.Role);

    private long ResolveVersion(ICommandToAggregate command)
    {
        var requested = command.Version > 0
            ? command.Version
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_model.Version == 0 || requested > _model.Version)
        {
            return requested;
        }

        if (_model.Version == long.MaxValue)
        {
            throw new InvalidOperationException("version: достигнут максимум DTF Version, previous+1 невозможен");
        }

        return _model.Version + 1;
    }
}

using Chat.Agents.Domain.Abstraction;
using Chat.Agents.Domain.Specifications;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Implementation;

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
        var (version, versionWarning) = ResolveVersion(command);
        var candidate = new AnemicModel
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
        var data = Commit(candidate);
        var validators = new IBusinessOperationValidator<IAgents, IAgentAnemicModel>[]
        {
            new NotRemovedValidator(),
            new AgentRootValidator(),
            new AgentIdentityValidator(),
            new SelfAgentValidator(),
            new SessionBindingValidator()
        };

        if (HasFailures(data, validators))
        {
            return new AggregateResultException<IAgents, IAgentAnemicModel>(data, validators);
        }

        if (_model.State == AgentState.Bound
            && _model.SessionBinding is not null
            && string.Equals(_model.SessionBinding.SessionId, sessionId, StringComparison.Ordinal))
        {
            return NoOp();
        }

        return Success(data, versionWarning);
    }

    public AggregateResult<IAgents, IAgentAnemicModel> DeregisterSession(ICommandToAggregate command)
    {
        var unchanged = Commit(_model);
        var notRemoved = new NotRemovedValidator();
        if (!notRemoved.IsSatisfiedBy(unchanged))
        {
            return new AggregateResultException<IAgents, IAgentAnemicModel>(unchanged, notRemoved);
        }

        if (!HasIdentity(_model))
        {
            return new AggregateResultSuccess<IAgents, IAgentAnemicModel>(unchanged);
        }

        var (version, versionWarning) = ResolveVersion(command);
        var candidate = new AnemicModel
        {
            Id = _model.Id,
            Version = version,
            CommandName = command.CommandName,
            SubjectName = command.SubjectName,
            CorrelationToken = command.CorrelationToken,
            Root = _model.Root,
            SessionBinding = null,
            State = AgentState.Unbound
        };
        var data = Commit(candidate);
        var validators = new IBusinessOperationValidator<IAgents, IAgentAnemicModel>[]
        {
            new AgentRootValidator(),
            new SelfAgentValidator(),
            new SessionBindingValidator()
        };

        if (HasFailures(data, validators))
        {
            return new AggregateResultException<IAgents, IAgentAnemicModel>(data, validators);
        }

        if (_model.State == AgentState.Unbound && _model.SessionBinding is null)
        {
            return NoOp();
        }

        return Success(data, versionWarning);
    }

    public AggregateResult<IAgents, IAgentAnemicModel> RemoveAgent(ICommandToAggregate command)
    {
        var (version, versionWarning) = ResolveVersion(command);
        var candidate = new AnemicModel
        {
            Id = _model.Id,
            Version = version,
            CommandName = command.CommandName,
            SubjectName = command.SubjectName,
            CorrelationToken = command.CorrelationToken,
            Root = _model.Root,
            SessionBinding = null,
            State = AgentState.Removed
        };
        var data = Commit(candidate);
        var validators = new IBusinessOperationValidator<IAgents, IAgentAnemicModel>[]
        {
            new NotRemovedValidator(),
            new AgentRootValidator(),
            new SessionBindingValidator()
        };

        return HasFailures(data, validators)
            ? new AggregateResultException<IAgents, IAgentAnemicModel>(data, validators)
            : Success(data, versionWarning);
    }

    private static bool HasIdentity(IAgentAnemicModel model)
        => !string.IsNullOrWhiteSpace(model.Root.Product) || !string.IsNullOrWhiteSpace(model.Root.Role);

    private static bool HasFailures(
        BusinessOperationData<IAgents, IAgentAnemicModel> data,
        IEnumerable<IBusinessOperationValidator<IAgents, IAgentAnemicModel>> validators)
        => validators.Any(validator => !validator.IsSatisfiedBy(data));

    private BusinessOperationData<IAgents, IAgentAnemicModel> Commit(IAgentAnemicModel candidate)
        => BusinessOperationData<IAgents, IAgentAnemicModel>.Commit<IAgents, IAgentAnemicModel>(_model, candidate);

    private BusinessOperationData<IAgents, IAgentAnemicModel> Commit()
        => Commit(_model);

    private (long Version, string? Warning) ResolveVersion(ICommandToAggregate command)
    {
        var requested = command.Version > 0
            ? command.Version
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_model.Version == 0 || requested > _model.Version)
        {
            return (requested, null);
        }

        if (_model.Version == long.MaxValue)
        {
            throw new InvalidOperationException("version: достигнут максимум DTF Version, previous+1 невозможен");
        }

        var adjusted = _model.Version + 1;
        return (adjusted, $"version: входная метка {requested} не монотонна; использована {adjusted} (previous+1)");
    }

    private AggregateResult<IAgents, IAgentAnemicModel> NoOp()
        => new AggregateResultSuccess<IAgents, IAgentAnemicModel>(Commit());

    private static AggregateResult<IAgents, IAgentAnemicModel> Success(
        BusinessOperationData<IAgents, IAgentAnemicModel> data,
        string? warning)
        => warning is null
            ? new AggregateResultSuccess<IAgents, IAgentAnemicModel>(data)
            : new OperationWarningResult(data, warning);
}

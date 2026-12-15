namespace Board.Api;

/// <summary>Точный allowlist карточек одного продукта и доверенная роль координатора.</summary>
public sealed class BoardProjectOptions
{
    public string RepositoryPath { get; set; } = string.Empty;
    public string Branch { get; set; } = string.Empty;
    /// <summary>Opt-in read-only observation of the local fetch sidecar; disabled by default.</summary>
    public bool ExternalSyncEnabled { get; set; }
    /// <summary>Required with opt-in: fetch-status-v1 or legacy-marker-only; never infer mode from file presence.</summary>
    public string? ExternalSyncSourceMode { get; set; }
    public List<string> CardPaths { get; set; } = new();
    /// <summary>Монотонный номер активации правил; откат только с большим номером.</summary>
    public long RulesEpoch { get; set; }
    /// <summary>Доверенный список ролей именно этого проекта; не глобальный enum Chat.</summary>
    public List<string> KnownRoles { get; set; } = new();
    /// <summary>Явный доверенный допуск к ревью; членства в KnownRoles недостаточно.</summary>
    public List<string> ReviewerRoles { get; set; } = new();
    public string? CoordinatorRole { get; set; }
    public BoardVerdictOptions? VerdictVerification { get; set; }
}

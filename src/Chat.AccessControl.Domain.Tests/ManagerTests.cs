using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Chat.AccessControl.Domain.Tests;

public sealed class ManagerTests
{
    [Fact]
    public void SetManagers_WhenOwnerReplacesList_ShouldDeduplicateAndAuthorizeNewManager()
    {
        var granted = AgentAccessFixture.GrantedWrite();
        var changed = AgentAccessFixture.Next(granted).SetManagers(
            AgentAccessFixture.Command("SetManagers", "@EX@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            new[] { "@PO", "@PO" });

        Assert.Equal(DomainOperationResultEnum.Success, changed.Result);
        Assert.Equal("@PO", Assert.Single(AgentAccessFixture.Model(changed).Managers).ManagerRole);
        var result = AgentAccessFixture.Next(changed).GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@PO", 3_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "NewProduct",
            5_000);
        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
    }

    [Fact]
    public void GrantRead_WhenWriteExistsForSameTarget_ShouldIssueReadIndependently()
    {
        var write = AgentAccessFixture.GrantedWrite();

        var read = AgentAccessFixture.Next(write).GrantReadAccess(
            AgentAccessFixture.Command("GrantReadAccess", "@LM@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            AgentAccessFixture.WriteTarget,
            5_000);

        Assert.Equal(DomainOperationResultEnum.Success, read.Result);
        var model = AgentAccessFixture.Model(read);
        Assert.Equal(AgentAccessFixture.WriteTarget, Assert.Single(model.WriteAccess.Targets).Target);
        Assert.Equal(AgentAccessFixture.WriteTarget, Assert.Single(model.ReadAccess.Targets).Target);
    }

    [Fact]
    public void GrantWrite_WhenLmOnExistingAggregateWithEmptyManagers_ShouldSucceed()
    {
        var existing = AgentAccessFixture.GrantedWrite(actor: "@EX@Chat");

        var result = AgentAccessFixture.Next(existing).GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@LM@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "@AR@XDiary",
            5_000);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        // Базовые менеджеры (владелец, LM) неубираемы; дополнительных нет.
        Assert.DoesNotContain(AgentAccessFixture.Model(existing).Managers, manager => manager.ManagerRole == "@PO");
    }

    [Fact]
    public void GrantRead_WhenOtherCollectionHoldsLegacyTargetWithoutExpiry_ShouldSucceed()
    {
        // Профиль @DO@Chat на проде (ES, DO 9d9756b0): write выдан до контракта AC3,
        // expiresAt отсутствует (0), ReadAccess пуст.Любой новый grant на такой агрегат
        // не должен падать по AC3 из-за чужой legacy-записи в другой коллекции.
        var legacy = AgentAccessFixture.LegacyAggregateWithWriteTargetWithoutExpiry();
        var result = legacy.GrantReadAccess(
            AgentAccessFixture.Command("GrantReadAccess", "@LM@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "@AR@XDiary",
            5_000);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.Equal("@AR@XDiary", Assert.Single(AgentAccessFixture.Model(result).ReadAccess.Targets).Target);
    }

    [Fact]
    public void Grant_WhenLegacyCollectionIsRebuiltNotSameReference_ShouldStillSucceedOnOtherTarget()
    {
        // LM 301e7a38 / AR cc7a58a7: рехидрация и GrantCandidate перестраивают коллекции
        // (Where/Append/ToArray) — ссылки теряются. Legacy узнаётся ПО ЗНАЧЕНИЮ, не по ссылке.
        var legacy = AgentAccessFixture.LegacyAggregateWithRebuiltWriteTargetsWithoutExpiry();

        var result = legacy.GrantReadAccess(
            AgentAccessFixture.Command("GrantReadAccess", "@LM@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "@AR@XDiary",
            5_000);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.Equal("@AR@XDiary", Assert.Single(AgentAccessFixture.Model(result).ReadAccess.Targets).Target);
    }

    [Fact]
    public void Grant_WhenNewTargetHasNoExpiryOnLegacyAggregate_ShouldStillReject()
    {
        // Ослабление AC3 для legacy не должно открывать выдачу без срока.
        var legacy = AgentAccessFixture.LegacyAggregateWithWriteTargetWithoutExpiry();

        var noExpiry = legacy.GrantReadAccess(
            AgentAccessFixture.Command("GrantReadAccess", "@LM@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "@AR@XDiary",
            0);

        Assert.Equal(DomainOperationResultEnum.Exception, noExpiry.Result);
        Assert.Contains(noExpiry.Reason, reason => reason.Contains("AC3", StringComparison.Ordinal));
    }

    [Fact]
    public void ReGrant_WhenLegacyTargetReissuedWithExpiry_ShouldReplaceSingleRecord()
    {
        // Канон LM 4f753e74: найдена неактивная запись той же цели → замена, копий нет.
        var legacy = AgentAccessFixture.LegacyAggregateWithWriteTargetWithoutExpiry();

        var reissued = legacy.GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@LM@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            AgentAccessFixture.WriteTarget,
            5_000);

        Assert.Equal(DomainOperationResultEnum.Success, reissued.Result);
        var target = Assert.Single(AgentAccessFixture.Model(reissued).WriteAccess.Targets);
        Assert.Equal(2_000, target.GrantedAt);
        Assert.Equal(5_000, target.ExpiresAt);
        Assert.Null(target.RevokedAt);
    }

    [Fact]
    public void GrantWrite_WhenLmOfAnotherProduct_ShouldReject()
    {
        // G-3: LM@XDiary не управляет правами субъектов в Chat (LM 21e196e8).
        var existing = AgentAccessFixture.GrantedWrite(actor: "@EX@Chat");

        var cross = AgentAccessFixture.Next(existing).GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@LM@XDiary", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "@AR@XDiary",
            5_000);
        var crossRead = AgentAccessFixture.Next(existing).GrantReadAccess(
            AgentAccessFixture.Command("GrantReadAccess", "@LM@XDiary", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "XDiary",
            5_000);
        var crossRevoke = AgentAccessFixture.Next(existing).RevokeWriteAccess(
            AgentAccessFixture.Command("RevokeWriteAccess", "@LM@XDiary", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            AgentAccessFixture.WriteTarget);

        Assert.Equal(DomainOperationResultEnum.Exception, cross.Result);
        Assert.Contains(cross.Reason, reason => reason.Contains("AC1", StringComparison.Ordinal));
        Assert.Equal(DomainOperationResultEnum.Exception, crossRead.Result);
        Assert.Equal(DomainOperationResultEnum.Exception, crossRevoke.Result);
    }

    [Fact]
    public void GrantWrite_WhenLmOfSameProduct_ShouldSucceedOnNewAndExistingAggregate()
    {
        var fresh = AgentAccessFixture.Empty().GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@LM@Chat", 1_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "@AR@XDiary",
            5_000);
        var existing = AgentAccessFixture.Next(fresh).GrantReadAccess(
            AgentAccessFixture.Command("GrantReadAccess", "@LM@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "XDiary",
            5_000);

        Assert.Equal(DomainOperationResultEnum.Success, fresh.Result);
        Assert.Equal(DomainOperationResultEnum.Success, existing.Result);
    }

    [Fact]
    public void GrantWrite_WhenOwnerFromAnyProduct_ShouldRemainManager()
    {
        var existing = AgentAccessFixture.GrantedWrite(actor: "@EX@Chat");

        var result = AgentAccessFixture.Next(existing).GrantReadAccess(
            AgentAccessFixture.Command("GrantReadAccess", "@EX@XDiary", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "XDiary",
            5_000);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
    }

    [Fact]
    public void SetManagers_WhenActorNotOwner_ShouldReject()
    {
        var granted = AgentAccessFixture.GrantedWrite();
        var result = AgentAccessFixture.Next(granted).SetManagers(
            AgentAccessFixture.Command("SetManagers", "@LM@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            new[] { "@PO" });

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Fact]
    public void SetManagers_WhenListEmpty_ShouldKeepOwnerAndLmAsManagers()
    {
        var changed = AgentAccessFixture.Empty().SetManagers(
            AgentAccessFixture.Command("SetManagers", "@EX@Chat", 1_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            Array.Empty<string>());
        var lmAllowed = AgentAccessFixture.Next(changed).GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@LM@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            AgentAccessFixture.WriteTarget,
            5_000);
        var allowed = AgentAccessFixture.Next(changed).GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@EX@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            AgentAccessFixture.WriteTarget,
            5_000);

        Assert.Empty(AgentAccessFixture.Model(changed).Managers);
        Assert.Equal(DomainOperationResultEnum.Success, lmAllowed.Result);
        Assert.Equal(DomainOperationResultEnum.Success, allowed.Result);
    }
}

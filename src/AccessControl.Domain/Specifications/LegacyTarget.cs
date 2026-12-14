using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

/// <summary>РљСЂРёС‚РµСЂРёР№ legacy-Р·Р°РїРёСЃРё: СЃСЂР°РІРЅРµРЅРёРµ РџРћ Р—РќРђР§Р•РќРР®, РЅРµ РїРѕ СЃСЃС‹Р»РєРµ.</summary>
internal static class LegacyTarget
{
    /// <summary>
    /// Р—Р°РїРёСЃСЊ Р±РµР· СЃСЂРѕРєР°, РєРѕС‚РѕСЂР°СЏ СѓР¶Рµ Р±С‹Р»Р° РІ Р°РіСЂРµРіР°С‚Рµ РґРѕ РєРѕРјР°РЅРґС‹ (С‚РѕС‚ Р¶Рµ target Рё grantedAt).
    /// РџРѕ Р·РЅР°С‡РµРЅРёСЋ, Р° РЅРµ РїРѕ ReferenceEquals: GrantCandidate Рё СЂРµС…РёРґСЂР°С†РёСЏ РїРµСЂРµСЃС‚СЂР°РёРІР°СЋС‚
    /// РєРѕР»Р»РµРєС†РёРё (Where/Append/ToArray), СЃСЃС‹Р»РєР° С‚РµСЂСЏРµС‚СЃСЏ РјРѕР»С‡Р°. РќРѕРІР°СЏ РєРѕРјР°РЅРґР° РІСЃРµРіРґР°
    /// СЃРѕР·РґР°С‘С‚ Р·Р°РїРёСЃСЊ СЃ grantedAt == version, РїРѕСЌС‚РѕРјСѓ СЃРѕРІРїР°РґРµРЅРёРµ СЃ СѓРЅР°СЃР»РµРґРѕРІР°РЅРЅРѕР№
    /// Р·Р°РїРёСЃСЊСЋ РїРѕРґРґРµР»Р°С‚СЊ РЅРµР»СЊР·СЏ.
    /// </summary>
    public static bool IsInherited(IAccessTarget target, IReadOnlyList<IAccessTarget> inherited)
        => target.ExpiresAt == 0
           && inherited.Any(existing =>
               existing.ExpiresAt == 0
               && existing.GrantedAt == target.GrantedAt
               && string.Equals(existing.Target, target.Target, StringComparison.OrdinalIgnoreCase));
}

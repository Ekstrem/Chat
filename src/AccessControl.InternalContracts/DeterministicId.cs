using System.Security.Cryptography;
using System.Text;

namespace AccessControl.InternalContracts;

/// <summary>Детерминированные идентификаторы строк проекций (MD5).</summary>
public static class DeterministicId
{
    public static Guid For(params string[] parts)
    {
        var payload = Encoding.UTF8.GetBytes(string.Join("|", parts));
        var hash = MD5.HashData(payload);
        return new Guid(hash);
    }
}